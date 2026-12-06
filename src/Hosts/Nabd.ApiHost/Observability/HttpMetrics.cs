namespace Nabd.ApiHost.Observability;

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Nabd.Ingestion;
using Nabd.SharedKernel;

/// <summary>
/// P6 spec 09 S2 — the ApiHost's in-process metric snapshot.
///
/// Per-process by nature: a restart resets every counter, which is exactly what a
/// Prometheus counter is for (the scraper turns resets into a new series epoch). The
/// counters are hot-path cheap: one ConcurrentDictionary lookup + one Interlocked per
/// request, and one Interlocked for a timeout.
///
/// What is deliberately absent: a route label (cardinality + a privacy surface), DB/host
/// metrics (they belong to the deferred node-exporter/scrape half), and histograms (no
/// consumer until Prometheus exists).
/// </summary>
public sealed class HttpMetrics
{
    private readonly ConcurrentDictionary<(string Method, int Status), Counter> _requests = new();
    private readonly long _startTimestamp = Stopwatch.GetTimestamp();
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private long _timeouts;

    /// <summary>Count one handled request. The middleware excludes the scrape and the probes.</summary>
    public void RecordRequest(string method, int statusCode)
    {
        var counter = _requests.GetOrAdd(
            (method.ToUpperInvariant(), statusCode), static _ => new Counter());
        Interlocked.Increment(ref counter.Value);
    }

    /// <summary>Count one request that the boundary answered with 503 + server:timeout.</summary>
    public void RecordTimeout() => Interlocked.Increment(ref _timeouts);

    public long Timeouts => Interlocked.Read(ref _timeouts);

    /// <summary>The scrape body: every counter this host owns, plus the process's age.</summary>
    public string Render(RejectionCounters rejections) =>
        PrometheusText.Render(Snapshot(rejections));

    public IReadOnlyList<MetricSample> Snapshot(RejectionCounters rejections)
    {
        ArgumentNullException.ThrowIfNull(rejections);

        var samples = new List<MetricSample>();

        foreach (var ((method, status), counter) in _requests)
        {
            samples.Add(new MetricSample(
                "http_requests_total",
                MetricKind.Counter,
                "HTTP requests handled by this process, by method and status.",
                Interlocked.Read(ref counter.Value),
                new Dictionary<string, string>
                {
                    ["method"] = method,
                    ["status"] = status.ToString(CultureInfo.InvariantCulture),
                }));
        }

        samples.Add(new MetricSample(
            "http_timeouts_total",
            MetricKind.Counter,
            "Requests that ended in a server-side dependency timeout (503).",
            Timeouts));

        samples.Add(new MetricSample(
            "process_uptime_seconds",
            MetricKind.Gauge,
            "Seconds since this process started.",
            Stopwatch.GetElapsedTime(_startTimestamp).TotalSeconds));

        samples.Add(new MetricSample(
            "process_start_time_seconds",
            MetricKind.Gauge,
            "Unix time when this process started.",
            _startedAt.ToUnixTimeMilliseconds() / 1000.0));

        foreach (var (code, count) in rejections.Snapshot().OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            samples.Add(new MetricSample(
                "http_rejected_total",
                MetricKind.Counter,
                "HTTP ingest rejections by reason code in this process.",
                count,
                new Dictionary<string, string> { ["code"] = code }));
        }

        return samples;
    }

    private sealed class Counter
    {
        public long Value;
    }
}

/// <summary>
/// Counts every request except the observability surfaces themselves: a scrape must not
/// feed its own counter, and the probes are infrastructure traffic, not product traffic.
/// Placed before authentication so a 401/403 is counted too.
/// </summary>
public sealed class RequestMetricsMiddleware(RequestDelegate next, HttpMetrics metrics)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        finally
        {
            if (!IsInfrastructure(context.Request.Path))
                metrics.RecordRequest(context.Request.Method, context.Response.StatusCode);
        }
    }

    private static bool IsInfrastructure(PathString path)
    {
        var value = path.Value ?? string.Empty;
        return value.StartsWith("/health", StringComparison.OrdinalIgnoreCase)
            || value.Equals("/metrics", StringComparison.OrdinalIgnoreCase);
    }
}
