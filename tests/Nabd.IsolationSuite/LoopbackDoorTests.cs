namespace Nabd.IsolationSuite;

using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Nabd.Ingestion;
using Nabd.ProcessingHost.Observability;
using Nabd.TelemetryStore;
using Xunit;

// P6 spec 09 S3b + P6 spec 13 S2 — the ProcessingHost's loopback door.
//
// One door, three paths, no public port:
//   * /metrics keeps its exact 0.0.4 contract, 404s everything else, and never
//     mutates the counters it reads (spec 09);
//   * /health/live is the process-up answer, and it must stay up when BOTH
//     dependencies are down — a liveness probe that needs Postgres is a lie;
//   * /health/ready requires the database AND every configured shard subscribed.
//     That last clause is the spec-09 finding made visible: a connected-but-
//     unsubscribed client looks up while the broker drops every delivery.

public sealed class LoopbackDoorTests : IClassFixture<PostgresFixture>
{
    private readonly PostgresFixture _pg;

    public LoopbackDoorTests(PostgresFixture pg) => _pg = pg;

    [Fact]
    public async Task the_door_answers_200_on_metrics_and_404_elsewhere()
    {
        var (metrics, scope) = ProcessingMetricsTests.Fresh((reconcile, _, _) => reconcile.Delivered(3));

        using (scope)
        {
            var started = await StartOnEphemeralPortAsync(metrics, _pg.Telemetry, new BrokerLink(1));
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
                await started.Door.StopAsync(default);
                started.Door.Dispose();
            }
        }
    }

    [Fact]
    public async Task liveness_is_200_even_when_the_database_and_the_broker_are_down()
    {
        using var dead = DeadStore();
        var (metrics, scope) = ProcessingMetricsTests.Fresh();

        using (scope)
        {
            // one configured shard, nothing connected — the worst honest state.
            var started = await StartOnEphemeralPortAsync(metrics, dead, new BrokerLink(1));
            try
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                using var live = await GetWithRetryAsync(client, started.Url + "health/live");

                Assert.Equal(HttpStatusCode.OK, live.StatusCode);
                using var doc = JsonDocument.Parse(await live.Content.ReadAsStringAsync());
                Assert.Equal("ok", doc.RootElement.GetProperty("status").GetString());
            }
            finally
            {
                await started.Door.StopAsync(default);
                started.Door.Dispose();
            }
        }
    }

    [Fact]
    public async Task ready_is_503_until_every_configured_shard_is_subscribed()
    {
        var (metrics, scope) = ProcessingMetricsTests.Fresh();
        var link = new BrokerLink(2);
        link.Subscribed(1);   // one of two — the half-subscribed consumer

        using (scope)
        {
            var started = await StartOnEphemeralPortAsync(metrics, _pg.Telemetry, link);
            try
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                using var response = await GetWithRetryAsync(client, started.Url + "health/ready");

                Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                Assert.Equal("degraded", doc.RootElement.GetProperty("status").GetString());
                Assert.Equal("ok", doc.RootElement.GetProperty("db").GetString());

                var broker = doc.RootElement.GetProperty("broker");
                Assert.Equal(2, broker.GetProperty("configured").GetInt32());
                Assert.Equal(1, broker.GetProperty("subscribed").GetInt32());
            }
            finally
            {
                await started.Door.StopAsync(default);
                started.Door.Dispose();
            }
        }
    }

    [Fact]
    public async Task ready_is_200_when_the_database_answers_and_every_shard_is_subscribed()
    {
        var (metrics, scope) = ProcessingMetricsTests.Fresh();
        var link = new BrokerLink(2);
        link.Subscribed(1);
        link.Subscribed(2);

        using (scope)
        {
            var started = await StartOnEphemeralPortAsync(metrics, _pg.Telemetry, link);
            try
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                using var response = await GetWithRetryAsync(client, started.Url + "health/ready");

                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                Assert.Equal("ok", doc.RootElement.GetProperty("status").GetString());
                Assert.Equal("ok", doc.RootElement.GetProperty("db").GetString());
                Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("version").GetString()));
            }
            finally
            {
                await started.Door.StopAsync(default);
                started.Door.Dispose();
            }
        }
    }

    [Fact]
    public async Task ready_is_503_when_the_database_is_dead_even_if_the_broker_is_fine()
    {
        using var dead = DeadStore();
        var (metrics, scope) = ProcessingMetricsTests.Fresh();
        var link = new BrokerLink(1);
        link.Subscribed(1);

        using (scope)
        {
            var started = await StartOnEphemeralPortAsync(metrics, dead, link);
            try
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                using var response = await GetWithRetryAsync(client, started.Url + "health/ready");

                Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
                using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                Assert.Equal("down", doc.RootElement.GetProperty("db").GetString());
                Assert.Equal(1, doc.RootElement.GetProperty("broker").GetProperty("subscribed").GetInt32());
            }
            finally
            {
                await started.Door.StopAsync(default);
                started.Door.Dispose();
            }
        }
    }

    private static TelemetryStoreDb DeadStore()
    {
        var source = new NpgsqlDataSourceBuilder(
            "Host=127.0.0.1;Port=1;Database=nabd;Username=nabd_app;Password=not-used;Timeout=1").Build();
        return new TelemetryStoreDb(source);
    }

    private sealed record Started(LoopbackDoor Door, string Url);

    private static async Task<Started> StartOnEphemeralPortAsync(
        PipelineMetrics metrics, TelemetryStoreDb db, BrokerLink link)
    {
        // The port race is real, so retry a couple of times on a bind failure.
        Exception? last = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var url = $"http://127.0.0.1:{FreePort()}/";
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [LoopbackDoor.UrlVariable] = url,
                })
                .Build();

            var door = new LoopbackDoor(
                metrics, db, link, configuration, NullLogger<LoopbackDoor>.Instance);
            try
            {
                await door.StartAsync(default);
                return new Started(door, url);
            }
            catch (InvalidOperationException ex)
            {
                last = ex;
                door.Dispose();
            }
        }

        throw new InvalidOperationException("could not bind the loopback door", last);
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
