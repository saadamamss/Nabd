namespace Nabd.IsolationSuite;

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Xunit;

// P5 spec 09 S1 — the fleet record over the real host (full middleware chain,
// JWT wall, the audited admin lane) on real Postgres.
//
// Fact owned here (5): GET /api/v1/platform/tenants as a real platform_admin
// answers 200 and every row carries `activeAssets`, `activeDevices` and
// `readings24h` as camelCase NUMBERS (never strings, never null); tenant_admin
// and viewer are 403; no token is 401.
//
// NOT here: the counts' semantics (AdminWallTests facts 1–3 own those) and the
// page (S2).

public sealed class PlatformFleetDoorTests : IClassFixture<PostgresFixture>, IDisposable
{
    private readonly PostgresFixture _pg;

    private readonly WebApplicationFactory<Program> _factory =
        new WebApplicationFactory<Program>().WithWebHostBuilder(b => b.UseEnvironment("Development"));

    private readonly HttpClient _client;

    public PlatformFleetDoorTests(PostgresFixture pg)
    {
        _pg = pg;
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    private static string Uid() => Guid.NewGuid().ToString("N")[..12].ToLowerInvariant();

    private sealed record Tenant(Guid Id, string AdminEmail, string AdminPassword, Guid AdminId);

    private sealed record Seat(string Token);

    private static readonly JsonSerializerOptions JsonWeb = new(JsonSerializerDefaults.Web);

    // ---- seeds: registration through the real door, tokens from real logins --

    private async Task<Tenant> RegisterAsync()
    {
        var email = $"{Uid()}@fleet-door.test";
        var posted = await SendAsync(HttpMethod.Post, "/api/v1/tenants", new
        {
            name = $"Fleet {Uid()}",
            slug = $"fleet-{Uid()}",
            adminEmail = email,
            adminDisplayName = "Fleet Admin",
            adminPassword = "CorrectHorse1!",
            adminLocale = "en",
        });
        Assert.Equal(HttpStatusCode.OK, posted.StatusCode);
        var root = JsonDocument.Parse(await posted.Content.ReadAsStringAsync()).RootElement;
        return new Tenant(
            root.GetProperty("tenant").GetProperty("tenantId").GetGuid(),
            email, "CorrectHorse1!",
            root.GetProperty("adminUser").GetProperty("userId").GetGuid());
    }

    private async Task<Seat> LoginAsync(string email, string password)
    {
        var login = await SendAsync(HttpMethod.Post, "/api/v1/auth/login", new { email, password });
        Assert.True(login.IsSuccessStatusCode, $"login {email} → {(int)login.StatusCode}");
        var root = JsonDocument.Parse(await login.Content.ReadAsStringAsync()).RootElement;
        return new Seat(root.GetProperty("accessToken").GetString()!);
    }

    /// <summary>No door assigns platform_admin (FR-03), so the directory row is
    /// made directly and the token is issued by a real login — as in
    /// FeedbackReadDoorTests.</summary>
    private async Task<Seat> PromoteAsync(Tenant tenant)
    {
        await using (var conn = await _pg.Owner.OpenConnectionAsync())
        await using (var cmd = new NpgsqlCommand(
            "UPDATE identity.user_roles SET role_code = 'platform_admin' WHERE user_id = @u AND tenant_id = @t",
            conn))
        {
            cmd.Parameters.AddWithValue("u", tenant.AdminId);
            cmd.Parameters.AddWithValue("t", tenant.Id);
            Assert.Equal(1, await cmd.ExecuteNonQueryAsync());
        }
        return await LoginAsync(tenant.AdminEmail, tenant.AdminPassword);
    }

    private async Task<Seat> CreateViewerAsync(Tenant tenant, Seat admin)
    {
        var email = $"{Uid()}-viewer@fleet-door.test";
        var created = await SendAsync(HttpMethod.Post, $"/api/v1/tenants/{tenant.Id}/users", new
        {
            targetTenantId = tenant.Id,
            email,
            displayName = "Fleet Viewer",
            locale = "en",
            password = "ViewerPass11!",
            roleCode = "viewer",
        }, admin.Token);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        return await LoginAsync(email, "ViewerPass11!");
    }

    // ---- usage fixtures (owner lane) -----------------------------------------

    private async Task SeedUsageAsync(Guid tenantId, int readings)
    {
        Guid template;
        await using (var conn = await _pg.Owner.OpenConnectionAsync())
        {
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO assets.asset_type_templates (key, name_ar, name_en)
                VALUES (@k, 'قالب', 'Fleet Door')
                RETURNING id
                """, conn);
            cmd.Parameters.AddWithValue("k", $"fleet-door-{Uid()}");
            template = (Guid)(await cmd.ExecuteScalarAsync())!;
        }

        var asset = Guid.NewGuid();
        var device = Guid.NewGuid();

        await using (var conn = await _pg.Owner.OpenConnectionAsync())
        {
            await using (var cmd = new NpgsqlCommand("""
                INSERT INTO assets.assets (id, tenant_id, template_id, name)
                VALUES (@id, @tenant, @template, 'Door asset')
                """, conn))
            {
                cmd.Parameters.AddWithValue("id", asset);
                cmd.Parameters.AddWithValue("tenant", tenantId);
                cmd.Parameters.AddWithValue("template", template);
                await cmd.ExecuteNonQueryAsync();
            }

            await using (var cmd = new NpgsqlCommand("""
                INSERT INTO assets.devices
                    (id, tenant_id, asset_id, template_id, name, token_hash)
                VALUES (@id, @tenant, @asset, @template, 'Door Probe', @hash)
                """, conn))
            {
                cmd.Parameters.AddWithValue("id", device);
                cmd.Parameters.AddWithValue("tenant", tenantId);
                cmd.Parameters.AddWithValue("asset", asset);
                cmd.Parameters.AddWithValue("template", template);
                cmd.Parameters.AddWithValue("hash", $"hash-{device:N}");
                await cmd.ExecuteNonQueryAsync();
            }

            await using (var cmd = new NpgsqlCommand("""
                INSERT INTO telemetry.readings
                    (time, received_at, tenant_id, device_id, channel_key, value, seq)
                SELECT now() - make_interval(secs => i * 60), now(), @tenant, @device,
                       'temperature', 5.0, i
                  FROM generate_series(0, @n - 1) AS i
                """, conn))
            {
                cmd.Parameters.AddWithValue("tenant", tenantId);
                cmd.Parameters.AddWithValue("device", device);
                cmd.Parameters.AddWithValue("n", readings);
                await cmd.ExecuteNonQueryAsync();
            }
        }
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string path, object? body, string? bearer = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
            request.Content = new StringContent(
                JsonSerializer.Serialize(body, JsonWeb), Encoding.UTF8, "application/json");
        if (bearer is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return await _client.SendAsync(request);
    }

    private static JsonElement FleetRow(JsonElement root, Guid tenantId) =>
        root.EnumerateArray().Single(r => r.GetProperty("tenantId").GetGuid() == tenantId);

    // ---- fact 5: the wire shape and the wall --------------------------------

    [Fact]
    public async Task the_fleet_door_answers_numbers_for_a_platform_admin_and_403_for_the_rest()
    {
        var a = await RegisterAsync();
        var b = await RegisterAsync();
        await SeedUsageAsync(a.Id, readings: 2);

        var aAdmin = await LoginAsync(a.AdminEmail, a.AdminPassword);
        var bAdmin = await LoginAsync(b.AdminEmail, b.AdminPassword);
        var viewer = await CreateViewerAsync(a, aAdmin);
        var platform = await PromoteAsync(a);

        // the wall before the shape: 401 no token, 403 tenant_admin, 403 viewer
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await SendAsync(HttpMethod.Get, "/api/v1/platform/tenants", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await SendAsync(HttpMethod.Get, "/api/v1/platform/tenants", null, bAdmin.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await SendAsync(HttpMethod.Get, "/api/v1/platform/tenants", null, viewer.Token)).StatusCode);

        var read = await SendAsync(HttpMethod.Get, "/api/v1/platform/tenants", null, platform.Token);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var root = JsonDocument.Parse(await read.Content.ReadAsStringAsync()).RootElement;

        var withUsage = FleetRow(root, a.Id);
        Assert.Equal(JsonValueKind.Number, withUsage.GetProperty("activeAssets").ValueKind);
        Assert.Equal(JsonValueKind.Number, withUsage.GetProperty("activeDevices").ValueKind);
        Assert.Equal(JsonValueKind.Number, withUsage.GetProperty("readings24h").ValueKind);
        Assert.Equal(1, withUsage.GetProperty("activeAssets").GetInt32());
        Assert.Equal(1, withUsage.GetProperty("activeDevices").GetInt32());
        Assert.Equal(2, withUsage.GetProperty("readings24h").GetInt64());

        // the empty tenant still has all three fields, at zero — a missing field
        // would make the page guess, and the page is not allowed to guess.
        var empty = FleetRow(root, b.Id);
        Assert.Equal(0, empty.GetProperty("activeAssets").GetInt32());
        Assert.Equal(0, empty.GetProperty("activeDevices").GetInt32());
        Assert.Equal(0, empty.GetProperty("readings24h").GetInt64());
        Assert.True(empty.GetProperty("isActive").GetBoolean());
    }
}
