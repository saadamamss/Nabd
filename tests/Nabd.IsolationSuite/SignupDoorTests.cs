namespace Nabd.IsolationSuite;

using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Nabd.ApiHost.Signup;

// P7 spec 01 S2 — the public signup door's per-address limit. The unit facts own
// the window's arithmetic; the door facts own the answer a stranger sees: three
// workspaces from one address, then 429 + Retry-After + a purposed code.

public sealed class SignupRateLimiterTests
{
    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private static readonly DateTimeOffset Noon = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void three_keys_never_share_a_bucket()
    {
        var limiter = new SignupRateLimiter(limitPerHour: 1, clock: new ManualClock(Noon));

        Assert.True(limiter.TryConsume("10.0.0.1", out _));
        Assert.True(limiter.TryConsume("10.0.0.2", out _));
        Assert.True(limiter.TryConsume("10.0.0.3", out _));
    }

    [Fact]
    public void the_attempt_past_the_limit_is_refused_with_a_wait()
    {
        var limiter = new SignupRateLimiter(limitPerHour: 3, clock: new ManualClock(Noon));

        Assert.True(limiter.TryConsume("10.0.0.1", out _));
        Assert.True(limiter.TryConsume("10.0.0.1", out _));
        Assert.True(limiter.TryConsume("10.0.0.1", out _));

        Assert.False(limiter.TryConsume("10.0.0.1", out var retryAfter));
        Assert.InRange(retryAfter, 1, 3600);
    }

    [Fact]
    public void the_window_slides_instead_of_resetting_on_an_hour()
    {
        var clock = new ManualClock(Noon);
        var limiter = new SignupRateLimiter(limitPerHour: 2, clock: clock);

        Assert.True(limiter.TryConsume("10.0.0.1", out _));
        clock.Advance(TimeSpan.FromMinutes(30));
        Assert.True(limiter.TryConsume("10.0.0.1", out _));
        Assert.False(limiter.TryConsume("10.0.0.1", out _));

        // the first attempt ages out of the window; the second is still inside it.
        clock.Advance(TimeSpan.FromMinutes(30) + TimeSpan.FromSeconds(1));
        Assert.True(limiter.TryConsume("10.0.0.1", out _));
        Assert.False(limiter.TryConsume("10.0.0.1", out _));
    }
}

public sealed class SignupDoorTests : IClassFixture<PostgresFixture>, IDisposable
{
    private readonly List<WebApplicationFactory<Program>> _factories = new();

    /// <summary>The limit the door test configures; the default is ten.</summary>
    private WebApplicationFactory<Program> Factory(int? limit)
    {
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development");
            if (limit is not null)
            {
                builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["NABD_SIGNUP_LIMIT_PER_HOUR"] = limit.Value.ToString(),
                    }));
            }
        });

        _factories.Add(factory);
        return factory;
    }

    public void Dispose()
    {
        foreach (var factory in _factories) factory.Dispose();
    }

    private static string Uid() => Guid.NewGuid().ToString("N")[..12].ToLowerInvariant();

    private static object Workspace(string uid) => new
    {
        name = $"Signup {uid}",
        slug = $"signup-{uid}",
        adminEmail = $"{uid}@signup-door.test",
        adminDisplayName = "Signup Admin",
        adminPassword = "CorrectHorse1!",
        adminLocale = "en",
    };

    private static async Task<HttpResponseMessage> RegisterAsync(HttpClient client, string uid) =>
        await client.PostAsync(
            "/api/v1/tenants",
            new StringContent(
                JsonSerializer.Serialize(Workspace(uid), new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                Encoding.UTF8,
                "application/json"));

    [Fact]
    public async Task the_fourth_workspace_from_one_address_is_429_with_retry_after()
    {
        using var client = Factory(limit: 3).CreateClient();

        for (var i = 0; i < 3; i++)
        {
            var created = await RegisterAsync(client, Uid());
            Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        }

        var refused = await RegisterAsync(client, Uid());
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);

        var root = JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("identity:signup_rate_limited", root.GetProperty("code").GetString());

        var wait = root.GetProperty("retryAfterSeconds").GetInt32();
        Assert.InRange(wait, 1, 3600);

        // the wait also rides the standard header (the feedback door's precedent).
        Assert.Equal(wait.ToString(), refused.Headers.RetryAfter?.Delta?.TotalSeconds.ToString("0"));
    }

    [Fact]
    public async Task the_first_signup_still_succeeds_with_the_default_limit()
    {
        using var client = Factory(limit: null).CreateClient();

        var created = await RegisterAsync(client, Uid());

        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
    }
}
