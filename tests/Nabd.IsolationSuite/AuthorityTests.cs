namespace Nabd.IsolationSuite;

using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Nabd.Admin;
using Nabd.ApiHost.Auth;
using Nabd.ApiHost.Controllers;
using Nabd.Identity.Contracts;
using Npgsql;
using Xunit;

// P5 spec 09b S3 — Authority: disjoint ladders, one role, one crossing.
//
// The unit facts (T3.1, T3.2, T3.10) inspect the extractors and the route table
// with no host; the door facts (T3.3, T3.4, T3.9) boot the real host and use
// REAL tokens from REAL logins — a hand-built role list would not prove the
// claim anatomy. T3.11 is the schema belt, asserted against the migrated DB.
//
// T3.9 is deliberately a DIRECT controller call: at HTTP the [PlatformAdmin]
// policy refuses a customer token with 403 first (T3.4), so only the action's
// own `PlatformFromUser` guard can answer 401 — which is what the fact pins.

public sealed class AuthorityTests : IClassFixture<PostgresFixture>, IDisposable
{
    private readonly PostgresFixture _pg;
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public AuthorityTests(PostgresFixture pg)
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

    private static readonly JsonSerializerOptions JsonWeb = new(JsonSerializerDefaults.Web);

    // ---- principals (the exact claim names Caller reads) ----------------------

    private static ClaimsPrincipal Principal(Guid sub, string? scope, string[] roles, Guid? tid = null)
    {
        var claims = new List<Claim> { new("sub", sub.ToString()) };
        if (scope is not null) claims.Add(new Claim("scope", scope));
        claims.AddRange(roles.Select(r => new Claim("roles", r)));
        if (tid is { } tenant) claims.Add(new Claim("tid", tenant.ToString()));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }

    // ---- T3.1: the tenant extractor refuses the platform lane ----------------

    [Fact]
    public void from_user_returns_null_for_a_platform_token()
    {
        var staff = Principal(Guid.NewGuid(), "platform", ["platform_admin"]);

        Assert.Null(Caller.FromUser(staff));
    }

    // ---- T3.2: the platform extractor is fail-shut on every wrong shape ------

    [Fact]
    public void platform_from_user_returns_null_for_every_wrong_shape()
    {
        var sub = Guid.NewGuid();

        Assert.Null(Caller.PlatformFromUser(
            Principal(sub, "platform", ["platform_admin"], tid: Guid.NewGuid())));
        Assert.Null(Caller.PlatformFromUser(
            Principal(sub, "tenant", ["platform_admin"])));
        Assert.Null(Caller.PlatformFromUser(
            Principal(sub, "platform", ["platform_admin", "viewer"])));
        Assert.Null(Caller.PlatformFromUser(
            Principal(sub, "platform", ["viewer"])));
        Assert.Null(Caller.PlatformFromUser(
            Principal(sub, null, ["platform_admin"])));
        Assert.Null(Caller.PlatformFromUser(
            Principal(sub, "platform", [])));

        // the one honest shape passes — and it has no tenant to misread
        var staff = Caller.PlatformFromUser(Principal(sub, "platform", ["platform_admin"]));
        Assert.NotNull(staff);
        Assert.Equal(sub, staff!.UserId);
        Assert.Equal(["platform_admin"], staff.RoleCodes);
    }

    // ---- T3.3: a staff token is 403 on EVERY tenant door ---------------------
    // A sweep, not one example: every [Viewer]/[TenantAdmin] action in the host
    // is called with a real platform token.

    [Fact]
    public async Task a_staff_token_is_403_on_every_viewer_and_tenant_admin_door()
    {
        var token = await StaffTokenAsync();
        var failures = new List<string>();

        foreach (var door in Doors(Policies.Viewer, Policies.TenantAdmin))
        {
            var response = await SendAsync(door.Verb, door.Path, token);
            if (response.StatusCode != HttpStatusCode.Forbidden)
                failures.Add($"{door.Name} {door.Verb} {door.Path} → {(int)response.StatusCode}");
        }

        Assert.True(failures.Count == 0, string.Join('\n', failures));
    }

    // ---- T3.4: a customer token is 403 on EVERY platform door ----------------

    [Fact]
    public async Task a_customer_token_is_403_on_every_platform_admin_door()
    {
        var token = await CustomerTokenAsync();
        var failures = new List<string>();

        foreach (var door in Doors(Policies.PlatformAdmin))
        {
            var response = await SendAsync(door.Verb, door.Path, token);
            if (response.StatusCode != HttpStatusCode.Forbidden)
                failures.Add($"{door.Name} {door.Verb} {door.Path} → {(int)response.StatusCode}");
        }

        Assert.True(failures.Count == 0, string.Join('\n', failures));
    }

    // ---- T3.9: the admin controller's OWN guard refuses the customer realm ----
    // The policy already 403s that token (T3.4); calling the action directly is
    // the only way to observe the extractor's 401 — and it proves the action
    // reads PlatformFromUser, not the tenant extractor.

    [Fact]
    public async Task the_admin_controller_answers_401_for_a_customer_token_and_200_for_a_staff_token()
    {
        var controller = new AdminController(
            new PlatformTenantAdmin(_pg.Admin, NullLogger<PlatformTenantAdmin>.Instance))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

        controller.HttpContext.User =
            Principal(Guid.NewGuid(), "tenant", ["tenant_admin"], tid: Guid.NewGuid());
        Assert.IsType<UnauthorizedResult>(await controller.ListTenants());

        controller.HttpContext.User =
            Principal(Guid.NewGuid(), "platform", ["platform_admin"]);
        Assert.IsType<OkObjectResult>(await controller.ListTenants());
    }

    // ---- T3.10: D1 is structural — no platform route creates a tenant --------

    [Fact]
    public void no_platform_route_creates_a_tenant()
    {
        var tenantDoors = Doors(Policies.PlatformAdmin)
            .Where(d => d.Route.Contains("tenants", StringComparison.Ordinal))
            .Select(d => $"{d.Verb} {d.Route}")
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
        [
            "GET tenants",
            "POST tenants/{tenantId:guid}/disable",
            "POST tenants/{tenantId:guid}/enable",
        ], tenantDoors);
    }

    // ---- T3.11: the database belt refuses a platform role row ----------------

    [Fact]
    public async Task user_roles_refuses_platform_admin()
    {
        var (tenantId, _) = await RegisterTenantAsync();
        var userId = Guid.NewGuid();

        await using var conn = await _pg.Owner.OpenConnectionAsync();

        await using (var user = new NpgsqlCommand("""
            INSERT INTO identity.users (id, tenant_id, email, display_name, locale, password_hash)
            VALUES (@id, @tenant, @email, 'Role Probe', 'en', 'x')
            """, conn))
        {
            user.Parameters.AddWithValue("id", userId);
            user.Parameters.AddWithValue("tenant", tenantId);
            user.Parameters.AddWithValue("email", $"{Uid()}@authority.test");
            await user.ExecuteNonQueryAsync();
        }

        var ex = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO identity.user_roles (user_id, role_code, tenant_id)
                VALUES (@user, 'platform_admin', @tenant)
                """, conn);
            cmd.Parameters.AddWithValue("user", userId);
            cmd.Parameters.AddWithValue("tenant", tenantId);
            await cmd.ExecuteNonQueryAsync();
        });

        Assert.Equal("23514", ex.SqlState);
        Assert.Equal("user_roles_not_platform", ex.ConstraintName);
    }

    // ---- the host's own route table (no test-side copy of the doors) ----------

    private sealed record Door(string Name, string Verb, string Route, string Path);

    private static IEnumerable<Door> Doors(params string[] policies)
    {
        foreach (var type in typeof(Caller).Assembly.GetTypes()
                     .Where(t => t.IsSubclassOf(typeof(ControllerBase)) && !t.IsAbstract))
        {
            var prefix = type.GetCustomAttribute<RouteAttribute>()?.Template ?? string.Empty;

            foreach (var action in type.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            {
                var wall = action.GetCustomAttribute<AuthorizeAttribute>();
                if (wall?.Policy is null || !policies.Contains(wall.Policy)) continue;

                var http = action.GetCustomAttributes().OfType<HttpMethodAttribute>().FirstOrDefault();
                if (http is null) continue;

                var route = http.Template ?? string.Empty;
                var joined = string.Join('/',
                    new[] { prefix, route }
                        .Where(p => !string.IsNullOrWhiteSpace(p))
                        .Select(p => p.Trim('/')));
                var path = "/" + Regex.Replace(joined, @"\{[^}]+\}", _ => Guid.NewGuid().ToString());

                yield return new Door(
                    $"{type.Name}.{action.Name}", http.HttpMethods.First(), route, path);
            }
        }
    }

    // ---- tokens from real doors ---------------------------------------------

    private async Task<string> StaffTokenAsync()
    {
        var email = $"staff-{Uid()}@authority.test";
        const string password = "StaffHorse1!";
        await _pg.CreatePlatformAdminAsync(email, password);

        var login = await SendAsync(HttpMethod.Post, "/api/v1/platform/auth/login",
            new { email, password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        var root = JsonDocument.Parse(await login.Content.ReadAsStringAsync()).RootElement;
        return root.GetProperty("accessToken").GetString()!;
    }

    private async Task<string> CustomerTokenAsync()
    {
        var (_, email) = await RegisterTenantAsync();
        return await LoginCustomerAsync(email);
    }

    private async Task<string> LoginCustomerAsync(string email)
    {
        var login = await SendAsync(HttpMethod.Post, "/api/v1/auth/login",
            new { email, password = "CorrectHorse1!" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        var root = JsonDocument.Parse(await login.Content.ReadAsStringAsync()).RootElement;
        return root.GetProperty("accessToken").GetString()!;
    }

    private async Task<(Guid TenantId, string Email)> RegisterTenantAsync()
    {
        var email = $"{Uid()}@authority.test";
        var posted = await SendAsync(HttpMethod.Post, "/api/v1/tenants", new
        {
            name = $"Authority {Uid()}",
            slug = $"authority-{Uid()}",
            adminEmail = email,
            adminDisplayName = "Authority Admin",
            adminPassword = "CorrectHorse1!",
            adminLocale = "en",
        });
        Assert.Equal(HttpStatusCode.OK, posted.StatusCode);

        var root = JsonDocument.Parse(await posted.Content.ReadAsStringAsync()).RootElement;
        return (root.GetProperty("tenant").GetProperty("tenantId").GetGuid(), email);
    }

    // ---- HTTP ----------------------------------------------------------------

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, string? bearer = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
            request.Content = new StringContent(
                JsonSerializer.Serialize(body, JsonWeb), Encoding.UTF8, "application/json");
        if (bearer is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return await _client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> SendAsync(string verb, string path, string bearer)
    {
        using var request = new HttpRequestMessage(new HttpMethod(verb), path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return await _client.SendAsync(request);
    }
}
