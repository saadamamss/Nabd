namespace Nabd.IsolationSuite;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Nabd.Assets.Contracts;
using Nabd.Identity;
using Nabd.Identity.Contracts;
using Nabd.SharedKernel;
using Xunit;

// P6 spec 09 S2 — the ApiHost's scrape door over REAL HTTP (the in-process host,
// HttpWallTests shape: full middleware chain, JWT wall, the real counters).
//
// The net pins the exposure, not the renderer (S1 owns the bytes):
//   * anonymous GET /metrics → 200 + the 0.0.4 content type;
//   * a handled request shows up in `http_requests_total{method,status}` — and a
//     401 is counted too, because the counter sits BEFORE the JWT wall;
//   * the probes and the scrape itself are infrastructure noise, never product
//     traffic (a scrape must not feed its own counter);
//   * a dependency timeout that becomes 503 also lands in `http_timeouts_total`;
//   * the process gauges exist and are sane; an unknown path is not the scrape.
//
// What is deliberately NOT here: the renderer facts (S1), the ProcessingHost
// listener (S3), and the scrape stack (deferred by the 2026-12-05 ruling).

public sealed class MetricsDoorTests : IClassFixture<PostgresFixture>, IDisposable
{
    private const string PrometheusV004 = "text/plain; version=0.0.4; charset=utf-8";

    private readonly PostgresFixture _pg;

    // one host per fact (xunit builds a new class instance per test) — so the
    // counters start at zero and a fact never reads another fact's traffic.
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public MetricsDoorTests(PostgresFixture pg)
    {
        _pg = pg;
        _factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(b => b.UseEnvironment("Development"));
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private static string Uid() => Guid.NewGuid().ToString("N")[..12].ToLowerInvariant();

    private static async Task<string> BodyAsync(HttpResponseMessage response) =>
        await response.Content.ReadAsStringAsync();

    private static async Task<string> ScrapeAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/metrics");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await BodyAsync(response);
    }

    // ---- fact 1 — the door is anonymous and speaks the notated format ---------

    [Fact]
    public async Task the_scrape_door_is_anonymous_and_speaks_the_exposition_format()
    {
        using var response = await _client.GetAsync("/metrics");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(PrometheusV004, response.Content.Headers.ContentType?.ToString());

        var body = await BodyAsync(response);
        Assert.Contains("# TYPE process_uptime_seconds gauge", body);
        Assert.Contains("# TYPE process_start_time_seconds gauge", body);
        Assert.Contains("process_uptime_seconds ", body);

        // the gauge cannot be negative; parse the one sample to prove it.
        var line = body.Split('\n').Single(l => l.StartsWith("process_uptime_seconds ", StringComparison.Ordinal));
        var value = double.Parse(line[(line.IndexOf(' ') + 1)..], System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(value >= 0, $"uptime was {value}");

        // the renderer's contract: a non-empty payload ends with a newline.
        Assert.EndsWith("\n", body);
    }

    // ---- fact 2 — a handled request is a series, 401 included -----------------

    [Fact]
    public async Task a_handled_request_appears_in_the_series_even_when_it_is_denied()
    {
        // a real protected door, no token: the JWT wall answers 401, and the
        // counter (before the wall) still sees it.
        using var denied = await _client.GetAsync("/api/v1/alerts");
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);

        var body = await ScrapeAsync(_client);
        Assert.Contains("http_requests_total{method=\"GET\",status=\"401\"} 1", body);
    }

    // ---- fact 3 — probes and scrapes are infrastructure, not product traffic --

    [Fact]
    public async Task the_probes_and_the_scrape_itself_are_not_counted()
    {
        using var live = await _client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);

        // two scrapes: neither may appear as an http_requests_total series.
        await ScrapeAsync(_client);
        var body = await ScrapeAsync(_client);

        Assert.DoesNotContain("http_requests_total", body);
        Assert.DoesNotContain("http_timeouts_total 1", body);   // no timeout happened
    }

    // ---- fact 4 — a dependency timeout lands in the timeout counter -----------

    [Fact]
    public async Task a_dependency_timeout_lands_in_the_timeout_counter()
    {
        var (email, password) = await SeedAdminAsync();

        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(b =>
            {
                b.UseEnvironment("Development");
                b.ConfigureTestServices(services =>
                {
                    // deterministic: the stub throws the measured Npgsql shape, so
                    // the suite never waits on a real 30 s command timeout.
                    services.RemoveAll<IAssetHistoryReader>();
                    services.AddSingleton<IAssetHistoryReader, TimingOutHistory>();
                });
            });
        using var client = factory.CreateClient();

        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var token = JsonDocument.Parse(await BodyAsync(login))
            .RootElement.GetProperty("accessToken").GetString()!;

        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"/api/v1/assets/{Guid.NewGuid()}/history?channel=temperature"
            + "&from=2026-11-18T00:00:00Z&to=2026-11-19T00:00:00Z");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var timedOut = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, timedOut.StatusCode);

        var body = await ScrapeAsync(client);
        Assert.Contains("http_timeouts_total 1", body);
        Assert.Contains("http_requests_total{method=\"GET\",status=\"503\"} 1", body);
    }

    // ---- fact 5 — an unknown path is not the scrape ---------------------------

    [Fact]
    public async Task an_unknown_path_is_not_the_scrape()
    {
        using var response = await _client.GetAsync("/metrics/does-not-exist");
        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("process_uptime_seconds", await BodyAsync(response));
    }

    // ---- seed: the real registration door, the app lane -----------------------

    private async Task<(string Email, string Password)> SeedAdminAsync()
    {
        var email = $"{Uid()}@metrics.test";
        var registered = await new TenantRegistration(_pg.Db).RegisterTenantAsync(
            new RegisterTenantRequest(
                Name: $"Metrics {Uid()}",
                Slug: $"metrics-{Uid()}",
                AdminEmail: email,
                AdminDisplayName: "Metrics Admin",
                AdminPassword: "CorrectHorse1!",
                AdminLocale: "en"));
        Assert.True(registered.IsSuccess, $"SETUP (registration): {registered.Error}");
        return (email, "CorrectHorse1!");
    }

    /// <summary>The measured Npgsql timeout shape, thrown where the real reader would throw it.</summary>
    private sealed class TimingOutHistory : IAssetHistoryReader
    {
        public Task<Result<AssetHistoryResult>> ReadAsync(
            CallerContext acting, Guid assetId, string? channel,
            DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken ct = default) =>
            Task.FromException<Result<AssetHistoryResult>>(
                new NpgsqlException("simulated command timeout", new TimeoutException("simulated")));
    }
}
