namespace Nabd.ProcessingHost.Observability;

using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Nabd.Ingestion;
using Nabd.SharedKernel;
using Nabd.TelemetryStore;

/// <summary>
/// P6 spec 09 S3b + P6 spec 13 S2 — the ProcessingHost's loopback door.
///
/// The worker has no HTTP surface (docker-compose: "processinghost no public port"),
/// so this <see cref="IHostedService"/> opens a LOOPBACK-ONLY <see cref="HttpListener"/>.
/// The URL is <c>NABD_METRICS_URL</c>, default <c>http://127.0.0.1:5108/</c>. One door,
/// three paths, everything else a 404:
///
/// <list type="bullet">
///   <item><c>GET /metrics</c> — the spec-09 scrape (0.0.4 text);</item>
///   <item><c>GET /health/live</c> — the process is up; never touches a dependency,
///     because a liveness probe that needs Postgres cannot tell "the worker is dead"
///     from "the database is dead";</item>
///   <item><c>GET /health/ready</c> — the database answers AND every configured shard
///     holds a granted subscription (plan/08 §6). The second clause is the spec-09
///     finding: a connected-but-unsubscribed consumer looks up and delivers nothing.</item>
/// </list>
///
/// The scrape reads <see cref="PipelineMetrics"/> and never writes a counter — a scrape
/// must not change what it measures. The readiness probe is bounded at 2 s: a hung
/// database answers 503 instead of holding a deploy's probe open.
///
/// The DB probe is deliberately repeated here rather than shared with the ApiHost's
/// <c>Readiness</c>: the two hosts are separate processes and separate projects, and the
/// room wall forbids the Ingestion/TelemetryStore rooms from depending on a host. If a
/// third host ever needs it, the probe moves into the TelemetryStore room.
/// </summary>
public sealed class LoopbackDoor : IHostedService, IDisposable
{
    public const string UrlVariable = "NABD_METRICS_URL";
    public const string DefaultUrl = "http://127.0.0.1:5108/";

    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(2);
    private static readonly string Version = ResolveVersion();

    private readonly PipelineMetrics _metrics;
    private readonly TelemetryStoreDb _db;
    private readonly BrokerLink _broker;
    private readonly ILogger<LoopbackDoor> _logger;
    private readonly string _prefix;
    private readonly HttpListener _listener = new();
    private readonly CancellationTokenSource _stopping = new();
    private Task? _acceptLoop;

    public LoopbackDoor(
        PipelineMetrics metrics,
        TelemetryStoreDb db,
        BrokerLink broker,
        IConfiguration configuration,
        ILogger<LoopbackDoor> logger)
    {
        _metrics = metrics;
        _db = db;
        _broker = broker;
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
                $"the loopback door could not bind '{_prefix}'", ex);
        }

        _logger.LogInformation("loopback door bound to {Prefix} (/metrics, /health/live, /health/ready)", _prefix);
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

            if (string.Equals(path, "/metrics", StringComparison.OrdinalIgnoreCase))
            {
                await WriteAsync(context, HttpStatusCode.OK, PrometheusText.ContentType,
                    _metrics.Render(), stopping).ConfigureAwait(false);
                return;
            }

            if (string.Equals(path, "/health/live", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(context, HttpStatusCode.OK, new { status = "ok" }, stopping)
                    .ConfigureAwait(false);
                return;
            }

            if (string.Equals(path, "/health/ready", StringComparison.OrdinalIgnoreCase))
            {
                var databaseUp = await DatabaseAnswersAsync(stopping).ConfigureAwait(false);
                var brokerUp = _broker.AllSubscribed;
                var ready = databaseUp && brokerUp;

                await WriteJsonAsync(
                    context,
                    ready ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable,
                    new
                    {
                        status = ready ? "ok" : "degraded",
                        db = databaseUp ? "ok" : "down",
                        broker = new
                        {
                            configured = _broker.ConfiguredShards,
                            connected = _broker.ConnectedShards,
                            subscribed = _broker.SubscribedShards,
                        },
                        version = Version,
                    },
                    stopping).ConfigureAwait(false);
                return;
            }

            context.Response.StatusCode = (int)HttpStatusCode.NotFound;
            context.Response.Close();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "a loopback door request failed");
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

    /// <summary>One bounded round trip against Postgres — a verdict, not a crash.</summary>
    private async Task<bool> DatabaseAnswersAsync(CancellationToken stopping)
    {
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        bound.CancelAfter(ProbeTimeout);
        try
        {
            await using var connection = await _db.OpenConnectionAsync(bound.Token).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            await command.ExecuteScalarAsync(bound.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception) when (!stopping.IsCancellationRequested)
        {
            return false;
        }
    }

    private static Task WriteJsonAsync(
        HttpListenerContext context, HttpStatusCode status, object body, CancellationToken stopping)
    {
        var json = JsonSerializer.Serialize(body);
        return WriteAsync(context, status, "application/json; charset=utf-8", json, stopping);
    }

    private static async Task WriteAsync(
        HttpListenerContext context, HttpStatusCode status, string contentType, string body, CancellationToken stopping)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        context.Response.StatusCode = (int)status;
        context.Response.ContentType = contentType;
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes, stopping).ConfigureAwait(false);
        context.Response.Close();
    }

    private static string Normalize(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return DefaultUrl;
        var trimmed = url.Trim();
        return trimmed.EndsWith("/", StringComparison.Ordinal) ? trimmed : trimmed + "/";
    }

    private static string ResolveVersion()
    {
        var assembly = typeof(LoopbackDoor).Assembly;
        return assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
               ?? assembly.GetName().Version?.ToString()
               ?? "unknown";
    }
}
