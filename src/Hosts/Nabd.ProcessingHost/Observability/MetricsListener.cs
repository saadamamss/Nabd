namespace Nabd.ProcessingHost.Observability;

using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Nabd.SharedKernel;

/// <summary>
/// P6 spec 09 S3 — the ProcessingHost's scrape door.
///
/// The worker has no HTTP surface (docker-compose: "processinghost no public port"),
/// so this <see cref="IHostedService"/> opens a LOOPBACK-ONLY
/// <see cref="HttpListener"/>. The URL is <c>NABD_METRICS_URL</c>, default
/// <c>http://127.0.0.1:5108/</c>; only <c>GET /metrics</c> is answered, everything
/// else is a 404. No public port, no container, no dashboard.
///
/// The listener reads <see cref="PipelineMetrics"/> and never writes a counter — a
/// scrape must not change what it measures.
/// </summary>
public sealed class MetricsListener : IHostedService, IDisposable
{
    public const string UrlVariable = "NABD_METRICS_URL";
    public const string DefaultUrl = "http://127.0.0.1:5108/";

    private readonly PipelineMetrics _metrics;
    private readonly ILogger<MetricsListener> _logger;
    private readonly string _prefix;
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _stopping = new();
    private Task? _acceptLoop;

    public MetricsListener(
        PipelineMetrics metrics,
        IConfiguration configuration,
        ILogger<MetricsListener> logger)
    {
        _metrics = metrics;
        _logger = logger;
        _prefix = Normalize(configuration[UrlVariable]);
    }

    /// <summary>The bound prefix — visible so a test can name the exact loopback URL.</summary>
    public string Prefix => _prefix;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _listener.Prefixes.Clear();
        _listener.Prefixes.Add(_prefix);
        try
        {
            _listener.Start();
        }
        catch (HttpListenerException ex)
        {
            // A taken loopback port is a real boot failure, not a silent degradation.
            throw new InvalidOperationException(
                $"the metrics listener could not bind '{_prefix}'", ex);
        }

        _logger.LogInformation("metrics listener bound to {Prefix}", _prefix);
        _acceptLoop = Task.Run(() => AcceptAsync(_stopping.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _stopping.Cancel();
        try
        {
            _listener.Stop();
        }
        catch (ObjectDisposedException)
        {
            // already closed — nothing to stop
        }

        if (_acceptLoop is not null)
        {
            try
            {
                await _acceptLoop.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                // the host's own stop deadline won; the listener is already stopped
            }
        }
    }

    public void Dispose()
    {
        _stopping.Cancel();
        try
        {
            _listener.Close();
        }
        catch (ObjectDisposedException)
        {
            // already closed
        }

        _stopping.Dispose();
    }

    private async Task AcceptAsync(CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception) when (stopping.IsCancellationRequested)
            {
                break;
            }
            catch (HttpListenerException)
            {
                // A listener that died for a reason other than our stop is a real
                // failure; rethrow so the host's log shows it, never a silent loop.
                if (stopping.IsCancellationRequested) break;
                throw;
            }

            _ = HandleAsync(context, stopping);
        }
    }

    private async Task HandleAsync(HttpListenerContext context, CancellationToken stopping)
    {
        try
        {
            var path = context.Request.Url?.AbsolutePath ?? "/";
            if (!string.Equals(path, "/metrics", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = (int)HttpStatusCode.NotFound;
                context.Response.Close();
                return;
            }

            var body = Encoding.UTF8.GetBytes(_metrics.Render());
            context.Response.StatusCode = (int)HttpStatusCode.OK;
            context.Response.ContentType = PrometheusText.ContentType;
            context.Response.ContentLength64 = body.Length;
            await context.Response.OutputStream.WriteAsync(body, stopping).ConfigureAwait(false);
            context.Response.Close();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "a metrics scrape failed");
            try
            {
                context.Response.Abort();
            }
            catch (ObjectDisposedException)
            {
                // the client went away first
            }
        }
    }

    private static string Normalize(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return DefaultUrl;
        var trimmed = url.Trim();
        return trimmed.EndsWith("/", StringComparison.Ordinal) ? trimmed : trimmed + "/";
    }
}
