namespace Nabd.IsolationSuite;

using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Nabd.ProcessingHost.Observability;
using Xunit;

// P6 spec 09 S3b — the ProcessingHost's loopback scrape door.
//
// This is the ONE unavoidable socket fact in the slice: bind :0 to learn a free
// port, close it, hand that port to the real HttpListener, scrape it, and prove it
// 200s /metrics, 404s everything else, and does not mutate the counters it reads.
// No DB, no container, no public port.

public sealed class MetricsListenerTests
{
    [Fact]
    public async Task the_listener_answers_200_on_metrics_and_404_elsewhere()
    {
        var (metrics, scope) = ProcessingMetricsTests.Fresh((reconcile, _, _) => reconcile.Delivered(3));

        using (scope)
        {
            var started = await StartOnEphemeralPortAsync(metrics);
            try
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

                using var scrape = await GetWithRetryAsync(client, started.Url + "metrics");
                Assert.Equal(HttpStatusCode.OK, scrape.StatusCode);
                Assert.Equal(
                    "text/plain; version=0.0.4; charset=utf-8",
                    scrape.Content.Headers.ContentType?.ToString());

                var body = await scrape.Content.ReadAsStringAsync();
                Assert.Contains("rules_evaluated_total", body);
                Assert.Contains("ingestion_delivered_total 3", body);

                using var missing = await client.GetAsync(started.Url + "nope");
                Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

                // a scrape is read-only: the value did not move.
                using var again = await client.GetAsync(started.Url + "metrics");
                Assert.Contains("ingestion_delivered_total 3", await again.Content.ReadAsStringAsync());
            }
            finally
            {
                await started.Listener.StopAsync(default);
                started.Listener.Dispose();
            }
        }
    }

    private sealed record Started(MetricsListener Listener, string Url);

    private static async Task<Started> StartOnEphemeralPortAsync(PipelineMetrics metrics)
    {
        // The port race is real, so retry a couple of times on a bind failure.
        Exception? last = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var url = $"http://127.0.0.1:{FreePort()}/";
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [MetricsListener.UrlVariable] = url,
                })
                .Build();

            var listener = new MetricsListener(
                metrics, configuration, NullLogger<MetricsListener>.Instance);
            try
            {
                await listener.StartAsync(default);
                return new Started(listener, url);
            }
            catch (InvalidOperationException ex)
            {
                last = ex;
                listener.Dispose();
            }
        }

        throw new InvalidOperationException("could not bind the metrics listener", last);
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static async Task<HttpResponseMessage> GetWithRetryAsync(HttpClient client, string url)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await client.GetAsync(url);
            }
            catch (HttpRequestException) when (attempt < 6)
            {
                // the accept loop may not have reached its first await yet.
                await Task.Delay(50);
            }
        }
    }
}
