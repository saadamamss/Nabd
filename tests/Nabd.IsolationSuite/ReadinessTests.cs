namespace Nabd.IsolationSuite;

using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Nabd.ApiHost.Health;
using Nabd.TelemetryStore;
using Xunit;

// P6 spec 13 S1 — the ApiHost's readiness door (plan/08 §6: readiness = "DB reachable";
// plan/08 §5: "/health" carries the version + commit sha).
//
// The old door was a P0 skeleton: status "degraded" forever, a hardcoded "0.1.0-p0",
// and zero database calls. These facts pin the replacement:
//   * the real database answers → ok, and a dead port answers down inside the deadline;
//   * the version is the SDK's informational string, sha included — never a literal;
//   * over real HTTP the door is 200 + db:"ok" with the rejection map intact, and 503
//     when the database is unreachable (a deploy probe must be able to tell them apart).
//
// What is deliberately NOT here: queue/broker readiness (the API has neither — D1),
// and any new health-check package.

public sealed class ReadinessTests : IClassFixture<PostgresFixture>
{
    private readonly PostgresFixture _pg;

    public ReadinessTests(PostgresFixture pg) => _pg = pg;

    private static TelemetryStoreDb DeadStore()
    {
        // port 1 refuses instantly; the connection string timeout is the backstop.
        var source = new NpgsqlDataSourceBuilder(
            "Host=127.0.0.1;Port=1;Database=nabd;Username=nabd_app;Password=not-used;Timeout=1").Build();
        return new TelemetryStoreDb(source);
    }

    [Fact]
    public async Task the_probe_says_yes_when_the_real_database_answers()
    {
        Assert.True(await Readiness.DatabaseAnswersAsync(_pg.Telemetry, default));
    }

    [Fact]
    public async Task the_probe_says_no_inside_the_deadline_when_nothing_listens()
    {
        using var dead = DeadStore();
        var clock = Stopwatch.StartNew();

        var up = await Readiness.DatabaseAnswersAsync(dead, default);

        clock.Stop();
        Assert.False(up);
        Assert.True(clock.Elapsed < Readiness.ProbeTimeout + TimeSpan.FromSeconds(1),
            $"a dead dependency must not hold the probe past the deadline (took {clock.Elapsed})");
    }

    [Fact]
    public void the_version_is_the_sdk_informational_string_with_a_commit_sha()
    {
        // The SDK bakes "1.0.0+<sha>"; a literal here is exactly the old lie.
        Assert.Matches(@"^\d+\.\d+\.\d+\+[0-9a-f]{7,40}$", Readiness.Version);
    }

    [Fact]
    public async Task over_http_a_live_database_is_200_with_ok_and_the_rejection_map()
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(b => b.UseEnvironment("Development"));
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("ok", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal("ok", doc.RootElement.GetProperty("db").GetString());
        Assert.Equal(Readiness.Version, doc.RootElement.GetProperty("version").GetString());
        Assert.Equal(JsonValueKind.Object, doc.RootElement.GetProperty("rejected").ValueKind);

        // liveness is untouched by this slice.
        using var live = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }

    [Fact]
    public async Task over_http_a_dead_database_is_503_not_a_quiet_200()
    {
        using var dead = DeadStore();
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(b =>
            {
                b.UseEnvironment("Development");
                b.ConfigureServices(services =>
                {
                    services.RemoveAll<TelemetryStoreDb>();
                    services.AddSingleton(dead);
                });
            });
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("degraded", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal("down", doc.RootElement.GetProperty("db").GetString());
    }
}
