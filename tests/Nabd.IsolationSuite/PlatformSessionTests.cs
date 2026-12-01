namespace Nabd.IsolationSuite;

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Nabd.Identity;
using Nabd.Identity.Contracts;
using Xunit;

// P5 spec 09b — the staff session lane, on the ONE auth door (T2.2, T2.4–T2.6, T2.9–T2.12).
//
// Two layers, each proven where it lives: the DOOR facts (T2.2, T2.4, T2.10, T2.11) boot the
// real host and speak HTTP; the SERVICE facts (T2.5, T2.6, T2.9, T2.12) drive the same
// UserAuthentication the host resolves, with a capturing sender and per-test throttle, so the
// session lane can be observed without the door's cookie ceremony. Seeds go through the real
// registration door; a staff row comes from the fixture's one helper (tenant_id NULL).
//
// T2.1 (a tenant login is unchanged after 0035) stays in HttpWallTests: it is the fact that
// catches a user-only LOGIN scope — the identity.tenants gate would read 0 rows and every
// tenant login would answer tenant_disabled.

public sealed class PlatformSessionTests : IClassFixture<PostgresFixture>, IDisposable
{
    private static string Uid() => Guid.NewGuid().ToString("N")[..12].ToLowerInvariant();

    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;
    private readonly PostgresFixture _pg;

    public PlatformSessionTests(PostgresFixture pg)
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

    // ---- seeds / helpers -------------------------------------------------------

    private static readonly JsonSerializerOptions JsonWeb = new(JsonSerializerDefaults.Web);

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, string? bearer = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
            request.Content = new StringContent(
                JsonSerializer.Serialize(body, JsonWeb), Encoding.UTF8, "application/json");
        if (bearer is not null)
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", bearer);
        return await _client.SendAsync(request);
    }

    private async Task<string> BodyAsync(HttpResponseMessage response) =>
        await response.Content.ReadAsStringAsync();

    private async Task<TenantRegistrationResult> RegisterAsync()
    {
        var registration = new TenantRegistration(_pg.Db);
        var result = await registration.RegisterTenantAsync(new RegisterTenantRequest(
            Name: $"Session {Uid()}",
            Slug: $"session-{Uid()}",
            AdminEmail: $"{Uid()}-admin@wall.test",
            AdminDisplayName: "Session Admin",
            AdminPassword: "CorrectHorse1!",
            AdminLocale: "en"));
        Assert.True(result.IsSuccess, $"SETUP failed (registration): {result.Error}");
        return result.Value;
    }

    private sealed class CapturingSender : IEmailSender
    {
        public List<EmailMessage> Sent { get; } = [];
        public Task SendAsync(EmailMessage message, CancellationToken ct = default)
        {
            Sent.Add(message);
            return Task.CompletedTask;
        }
    }

    private UserAuthentication NewAuth(CapturingSender sender) =>
        new(_pg.Db, new LoginThrottle(), sender);

    // The reset template puts the link alone on its own line; the token is its last segment.
    private static string TokenOf(EmailMessage mail)
    {
        var link = mail.BodyText
            .Split('\n')
            .Last(line => line.StartsWith("https://", StringComparison.Ordinal));
        return link.Split('/').Last();
    }

    private static JwtPayload Payload(string accessToken) =>
        new JwtSecurityTokenHandler().ReadJwtToken(accessToken).Payload;

    private async Task<long> CountTokensVisibleAsync(Guid scopeUser, Guid otherUser)
    {
        var (conn, tx) = await _pg.Db.OpenUserScopeAsync(scopeUser);
        try
        {
            await using var cmd = new NpgsqlCommand(
                "SELECT count(*) FROM identity.refresh_tokens WHERE user_id = @u", conn, tx);
            cmd.Parameters.AddWithValue("u", otherUser);
            var count = (long)(await cmd.ExecuteScalarAsync())!;
            await tx.RollbackAsync();
            return count;
        }
        finally
        {
            await conn.DisposeAsync();
        }
    }

    // ---- T2.2: the single door mints a staff session for a staff row ----------

    [Fact]
    public async Task a_staff_login_on_the_single_door_mints_scope_platform_with_no_tid()
    {
        var email = $"staff-{Uid()}@wall.test";
        const string password = "StaffHorse1!";
        await _pg.CreatePlatformAdminAsync(email, password);

        var login = await SendAsync(HttpMethod.Post, "/api/v1/auth/login",
            new { email, password });

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var root = JsonDocument.Parse(await BodyAsync(login)).RootElement;
        var user = root.GetProperty("user");

        Assert.False(user.TryGetProperty("tenantId", out _));     // omitted: null, the realm itself
        Assert.Equal("platform_admin", user.GetProperty("role").GetString());
        Assert.Equal(email, user.GetProperty("email").GetString());
        Assert.Equal("Platform Staff", user.GetProperty("displayName").GetString());

        var payload = Payload(root.GetProperty("accessToken").GetString()!);
        Assert.Equal("platform", payload["scope"]);
        Assert.Equal("platform_admin", payload["roles"]);
        Assert.False(payload.ContainsKey("tid"));                 // no tenant claim at all

        // One cookie, the one refresh door (spec 09b): a staff session rides the same cookie
        // name as a customer session, because one browser holds one session at a time.
        var cookies = login.Headers.TryGetValues("Set-Cookie", out var values)
            ? string.Join("\n", values)
            : string.Empty;
        Assert.Contains("nabd_refresh=", cookies);
        Assert.DoesNotContain("nabd_platform_refresh", cookies);
    }

    // ---- T2.4: one door serves both realms; the separate staff door is gone ----

    [Fact]
    public async Task the_single_door_serves_both_realms_and_no_second_login_door_exists()
    {
        var tenant = await RegisterAsync();
        var staffEmail = $"staff-{Uid()}@wall.test";
        await _pg.CreatePlatformAdminAsync(staffEmail, "StaffHorse1!");

        var customer = await SendAsync(HttpMethod.Post, "/api/v1/auth/login",
            new { email = tenant.AdminUser.Email, password = "CorrectHorse1!" });
        Assert.Equal(HttpStatusCode.OK, customer.StatusCode);
        var customerRoot = JsonDocument.Parse(await BodyAsync(customer)).RootElement;
        Assert.Equal("tenant", Payload(customerRoot.GetProperty("accessToken").GetString()!)["scope"]);

        var staff = await SendAsync(HttpMethod.Post, "/api/v1/auth/login",
            new { email = staffEmail, password = "StaffHorse1!" });
        Assert.Equal(HttpStatusCode.OK, staff.StatusCode);
        var staffRoot = JsonDocument.Parse(await BodyAsync(staff)).RootElement;
        Assert.Equal("platform", Payload(staffRoot.GetProperty("accessToken").GetString()!)["scope"]);

        // No realm can be requested, and the old staff door is not there to request one on:
        // whatever the pipeline answers (a challenge, not a session), no token is minted.
        var gone = await SendAsync(HttpMethod.Post, "/api/v1/platform/auth/login",
            new { email = staffEmail, password = "StaffHorse1!" });
        Assert.NotEqual(HttpStatusCode.OK, gone.StatusCode);
        Assert.DoesNotContain("accessToken", await BodyAsync(gone));
    }

    // ---- T2.5: an unactivated staff row, then the platform reset sets a password --

    [Fact]
    public async Task an_unactivated_staff_row_is_refused_until_the_shared_reset_sets_a_password()
    {
        var email = $"invited-{Uid()}@wall.test";
        var id = await _pg.CreatePlatformAdminAsync(email, password: null);

        await using (var conn = await _pg.Owner.OpenConnectionAsync())
        await using (var probe = new NpgsqlCommand(
            "SELECT password_hash IS NULL FROM identity.users WHERE id = @id", conn))
        {
            probe.Parameters.AddWithValue("id", id);
            Assert.True((bool)(await probe.ExecuteScalarAsync())!, "setup: the invited row must have no hash");
        }

        var sender = new CapturingSender();
        var auth = NewAuth(sender);

        var refused = await auth.LoginAsync(new LoginRequest(email, "Whatever99!", "10.0.0.9"));
        Assert.False(refused.IsSuccess);
        Assert.Equal(IdentityErrors.InvalidCredentials, refused.Error);

        var requested = await auth.RequestPasswordResetAsync(
            new ResetPasswordRequest(email, "10.0.0.9"));
        Assert.True(requested.IsSuccess, requested.Error);
        var token = TokenOf(Assert.Single(sender.Sent));

        var confirmed = await auth.ConfirmPasswordResetAsync(
            new ResetConfirmRequest(token, "FreshStaff9!"));
        Assert.True(confirmed.IsSuccess, confirmed.Error);

        var opens = await auth.LoginAsync(new LoginRequest(email, "FreshStaff9!", "10.0.0.9"));
        Assert.True(opens.IsSuccess, opens.Error ?? "the reset password must open the platform door");
        Assert.Null(opens.Value.User.TenantId);
        Assert.Equal("platform", Payload(opens.Value.AccessToken)["scope"]);
    }

    // ---- T2.6: the single refresh rotates; a replay still kills every session ----

    [Fact]
    public async Task refresh_rotates_a_staff_session_and_replay_revokes_them_all()
    {
        var email = $"staff-{Uid()}@wall.test";
        const string password = "StaffHorse1!";
        await _pg.CreatePlatformAdminAsync(email, password);

        var auth = NewAuth(new CapturingSender());

        var login = await auth.LoginAsync(new LoginRequest(email, password, "10.0.0.10"));
        Assert.True(login.IsSuccess, login.Error ?? "staff login refused");
        var rt1 = login.Value.RefreshToken;

        var first = await auth.RefreshAsync(new RefreshRequest(rt1));
        Assert.True(first.IsSuccess, first.Error ?? "platform refresh refused");
        Assert.NotEqual(rt1, first.Value.RefreshToken);
        Assert.Null(first.Value.User.TenantId);
        Assert.Equal("platform", Payload(first.Value.AccessToken)["scope"]);

        // presenting the spent token is a replay: the honest one dies with it (revoke-all, per user)
        var spent = await auth.RefreshAsync(new RefreshRequest(rt1));
        Assert.False(spent.IsSuccess);
        Assert.Equal(IdentityErrors.InvalidCredentials, spent.Error);

        var honest = await auth.RefreshAsync(new RefreshRequest(first.Value.RefreshToken));
        Assert.False(honest.IsSuccess);
        Assert.Equal(IdentityErrors.InvalidCredentials, honest.Error);
    }

    // ---- T2.9: zero role rows is a refusal, not a silent viewer ---------------

    [Fact]
    public async Task a_tenant_user_with_no_role_rows_is_refused_at_login()
    {
        var tenant = await RegisterAsync();

        await using (var conn = await _pg.Owner.OpenConnectionAsync())
        await using (var strip = new NpgsqlCommand(
            "DELETE FROM identity.user_roles WHERE user_id = @u", conn))
        {
            strip.Parameters.AddWithValue("u", tenant.AdminUser.UserId);
            Assert.Equal(1, await strip.ExecuteNonQueryAsync());
        }

        var auth = NewAuth(new CapturingSender());
        var login = await auth.LoginAsync(new LoginRequest(
            tenant.AdminUser.Email, "CorrectHorse1!", "10.0.0.11"));

        Assert.False(login.IsSuccess);
        Assert.Equal(IdentityErrors.InvalidCredentials, login.Error);
    }

    // ---- T2.10: the shared reset door answers every address the same way -------

    [Fact]
    public async Task the_shared_reset_door_answers_204_and_tokens_only_the_address_that_owns_it()
    {
        var tenant = await RegisterAsync();
        var unknown = $"{Uid()}-ghost@wall.test";

        var known = await SendAsync(HttpMethod.Post, "/api/v1/auth/reset-password",
            new { email = tenant.AdminUser.Email });
        Assert.Equal(HttpStatusCode.NoContent, known.StatusCode);

        var ghost = await SendAsync(HttpMethod.Post, "/api/v1/auth/reset-password",
            new { email = unknown });
        Assert.Equal(HttpStatusCode.NoContent, ghost.StatusCode);   // same answer for every address

        await using var conn = await _pg.Owner.OpenConnectionAsync();
        await using var count = new NpgsqlCommand("""
            SELECT count(*) FROM identity.password_reset_tokens r
              JOIN identity.users u ON u.id = r.user_id
             WHERE u.email = @e
            """, conn);
        count.Parameters.AddWithValue("e", tenant.AdminUser.Email);
        Assert.Equal(1L, (long)(await count.ExecuteScalarAsync())!);   // only the real row is tokenised
    }

    // ---- T2.11: logout is idempotent, staff or customer, on the one door ------ 

    [Fact]
    public async Task logout_is_idempotent_on_the_single_door()
    {
        var tenant = await RegisterAsync();

        var customerLogin = await SendAsync(HttpMethod.Post, "/api/v1/auth/login",
            new { email = tenant.AdminUser.Email, password = "CorrectHorse1!" });
        Assert.Equal(HttpStatusCode.OK, customerLogin.StatusCode);

        Assert.Equal(HttpStatusCode.NoContent,
            (await SendAsync(HttpMethod.Post, "/api/v1/auth/logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await SendAsync(HttpMethod.Post, "/api/v1/auth/logout", null)).StatusCode);

        var staffEmail = $"staff-{Uid()}@wall.test";
        await _pg.CreatePlatformAdminAsync(staffEmail, "StaffHorse1!");

        var staffLogin = await SendAsync(HttpMethod.Post, "/api/v1/auth/login",
            new { email = staffEmail, password = "StaffHorse1!" });
        Assert.Equal(HttpStatusCode.OK, staffLogin.StatusCode);

        Assert.Equal(HttpStatusCode.NoContent,
            (await SendAsync(HttpMethod.Post, "/api/v1/auth/logout", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await SendAsync(HttpMethod.Post, "/api/v1/auth/logout", null)).StatusCode);
    }

    // ---- T2.12: the session lane is per USER, not per tenant ------------------

    [Fact]
    public async Task a_session_scope_reaches_only_its_own_users_tokens_and_a_logout_spares_the_colleague()
    {
        var tenant = await RegisterAsync();
        var adminId = tenant.AdminUser.UserId;
        var tenantId = tenant.Tenant.TenantId;

        var viewerEmail = $"{Uid()}-viewer@wall.test";
        var created = await new UserManagement(_pg.Db).CreateUserAsync(
            new CallerContext(adminId, tenantId, ["tenant_admin"]),
            new NewUserRequest(tenantId, viewerEmail, "Session Viewer", "en", "ViewerPass11!", "viewer"));
        Assert.True(created.IsSuccess, created.Error);
        var viewerId = created.Value.UserId;

        var auth = NewAuth(new CapturingSender());

        var adminLogin = await auth.LoginAsync(new LoginRequest(tenant.AdminUser.Email, "CorrectHorse1!", "10.0.0.12"));
        var viewerLogin = await auth.LoginAsync(new LoginRequest(viewerEmail, "ViewerPass11!", "10.0.0.12"));
        Assert.True(adminLogin.IsSuccess, adminLogin.Error);
        Assert.True(viewerLogin.IsSuccess, viewerLogin.Error);

        // The DB wall itself: one user's scope cannot see the other's rows, same tenant or not.
        Assert.Equal(0, await CountTokensVisibleAsync(adminId, viewerId));
        Assert.Equal(0, await CountTokensVisibleAsync(viewerId, adminId));
        Assert.Equal(1, await CountTokensVisibleAsync(adminId, adminId));

        // And behaviourally: the admin's logout revokes the admin's lease only.
        var loggedOut = await auth.LogoutAsync(new RefreshRequest(adminLogin.Value.RefreshToken));
        Assert.True(loggedOut.IsSuccess, loggedOut.Error);

        var adminRefresh = await auth.RefreshAsync(new RefreshRequest(adminLogin.Value.RefreshToken));
        Assert.False(adminRefresh.IsSuccess);

        var viewerRefresh = await auth.RefreshAsync(new RefreshRequest(viewerLogin.Value.RefreshToken));
        Assert.True(viewerRefresh.IsSuccess, viewerRefresh.Error ?? "a colleague's logout must not kill this session");
    }

    // ---- T2.7/T2.8 (S2c): the self doors touch only the caller -----------------

    private async Task<(string Hash, string Locale)> RowAsync(Guid userId)
    {
        await using var conn = await _pg.Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT password_hash, locale FROM identity.users WHERE id = @u", conn);
        cmd.Parameters.AddWithValue("u", userId);
        await using var reader = await cmd.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync(), "the row must exist");
        return (reader.GetString(0), reader.GetString(1));
    }

    private async Task<Guid> CreateViewerAsync(TenantRegistrationResult tenant, string email)
    {
        var created = await new UserManagement(_pg.Db).CreateUserAsync(
            new CallerContext(tenant.AdminUser.UserId, tenant.Tenant.TenantId, ["tenant_admin"]),
            new NewUserRequest(tenant.Tenant.TenantId, email, "Self Viewer", "en", "ViewerPass11!", "viewer"));
        Assert.True(created.IsSuccess, created.Error);
        return created.Value.UserId;
    }

    [Fact]
    public async Task the_self_password_door_changes_only_the_callers_hash()
    {
        var tenant = await RegisterAsync();
        var adminId = tenant.AdminUser.UserId;
        var otherId = await CreateViewerAsync(tenant, $"{Uid()}-other@wall.test");

        var login = await SendAsync(HttpMethod.Post, "/api/v1/auth/login",
            new { email = tenant.AdminUser.Email, password = "CorrectHorse1!" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var token = JsonDocument.Parse(await BodyAsync(login)).RootElement
            .GetProperty("accessToken").GetString()!;

        var adminBefore = await RowAsync(adminId);
        var otherBefore = await RowAsync(otherId);

        var change = await SendAsync(HttpMethod.Patch, "/api/v1/auth/password",
            new { currentPassword = "CorrectHorse1!", newPassword = "RotatedHorse22!" }, token);
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);

        var adminAfter = await RowAsync(adminId);
        var otherAfter = await RowAsync(otherId);
        Assert.NotEqual(adminBefore.Hash, adminAfter.Hash);                     // the caller's hash changed
        Assert.Equal(otherBefore.Hash, otherAfter.Hash);                        // BYTE-identical: no neighbour moved
        Assert.Equal(otherBefore.Locale, otherAfter.Locale);
    }

    [Fact]
    public async Task the_self_locale_door_changes_only_the_callers_locale()
    {
        var tenant = await RegisterAsync();
        var adminId = tenant.AdminUser.UserId;
        var viewerEmail = $"{Uid()}-viewer@wall.test";
        var viewerId = await CreateViewerAsync(tenant, viewerEmail);

        // A viewer uses the door directly: own language is not a role operation.
        var login = await SendAsync(HttpMethod.Post, "/api/v1/auth/login",
            new { email = viewerEmail, password = "ViewerPass11!" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var token = JsonDocument.Parse(await BodyAsync(login)).RootElement
            .GetProperty("accessToken").GetString()!;

        var adminBefore = await RowAsync(adminId);

        var change = await SendAsync(HttpMethod.Patch, "/api/v1/auth/locale",
            new { locale = "ar" }, token);
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);

        Assert.Equal("ar", (await RowAsync(viewerId)).Locale);
        Assert.Equal(adminBefore.Locale, (await RowAsync(adminId)).Locale);

        // Only the two shipped locales pass the door (FR-06).
        var refused = await SendAsync(HttpMethod.Patch, "/api/v1/auth/locale",
            new { locale = "fr" }, token);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains(IdentityErrors.InvalidLocale, await BodyAsync(refused));
        Assert.Equal("ar", (await RowAsync(viewerId)).Locale);
    }
}
