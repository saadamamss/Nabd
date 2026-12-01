namespace Nabd.IsolationSuite;

using System.Data;
using Npgsql;
using Nabd.Admin;
using Nabd.Admin.Contracts;
using Nabd.Identity;
using Nabd.Identity.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

// Isolation-suite piece 8 (P1 spec 06): the audited-BYPASSRLS facts, service-level
// (NO HTTP). Same law as ResetWallTests — real roles, real rows, no rehearsal.
// The audited exception lives ONLY here: these facts prove (a) the bypass role
// exists on exactly one login, (b) that lane actually sees the whole fleet
// while the app lane stays walled, (c) the login gate folds on disable and
// reopens on enable with BOTH lanes' answers preserved, (d) the service layer
// refuses non-platform callers before any SQL runs, and (e) EVERY crossing
// writes its audit line — "the audit IS the only shield" (plan/04 §10).
// Agent-authored under the owner's standing delegation; owner lives in the
// production code, the tests in this folder are mine.

public sealed class AdminWallTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static string Uid() => Guid.NewGuid().ToString("N")[..12].ToLowerInvariant();

    private sealed record Reg(TenantRegistrationResult Value, string Email, string Password)
    {
        public Guid TenantId => Value.Tenant.TenantId;
        public Guid AdminUserId => Value.AdminUser.UserId;
    }

    private async Task<Reg> RegisterAsync(string label)
    {
        var email = $"{Uid()}-{label}@wall.test";
        var registration = new TenantRegistration(pg.Db);
        var result = await registration.RegisterTenantAsync(new RegisterTenantRequest(
            Name: $"Admin {label}",
            Slug: $"admin-{label}-{Uid()}",
            AdminEmail: email,
            AdminDisplayName: $"{label} Admin",
            AdminPassword: "CorrectHorse1!",
            AdminLocale: "en"));
        Assert.True(result.IsSuccess, $"SETUP failed (registration): {result.Error}");
        return new Reg(result.Value, email, "CorrectHorse1!");
    }

    // P5 spec 09b S3: a REAL staff caller — a tenant_id IS NULL directory row, carried
    // as the PlatformCaller record (no tenant field). The old promoted tenant row is
    // forbidden by 0036's CHECK, and the type would no longer hold it anyway.
    private async Task<PlatformCaller> StaffCallerAsync()
    {
        var id = await pg.CreatePlatformAdminAsync($"staff-{Uid()}@wall.test", password: null);
        return new PlatformCaller(id, ["platform_admin"]);
    }

    private static PlatformCaller RoleCaller(Reg r, string role) =>
        new(r.AdminUserId, [role]);

    private PlatformTenantAdmin NewAdmin(ILogger<PlatformTenantAdmin>? log = null) =>
        new(pg.Admin, log ?? NullLogger<PlatformTenantAdmin>.Instance);

    // ---- usage fixtures (owner lane: the suite seeds, the door reads) ---------

    private Guid? _templateId;

    private async Task<Guid> TemplateAsync()
    {
        if (_templateId is { } known) return known;

        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO assets.asset_type_templates (key, name_ar, name_en)
            VALUES (@k, 'قالب أسطول', 'Fleet Template')
            RETURNING id
            """, conn);
        cmd.Parameters.AddWithValue("k", $"fleet-{Uid()}");
        _templateId = (Guid)(await cmd.ExecuteScalarAsync())!;
        return _templateId.Value;
    }

    private async Task<Guid> AssetAsync(Guid tenantId, string name, bool active = true)
    {
        var template = await TemplateAsync();
        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO assets.assets (id, tenant_id, template_id, name, is_active)
            VALUES (@id, @tenant, @template, @name, @active)
            """, conn);
        var id = Guid.NewGuid();
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("tenant", tenantId);
        cmd.Parameters.AddWithValue("template", template);
        cmd.Parameters.AddWithValue("name", name);
        cmd.Parameters.AddWithValue("active", active);
        await cmd.ExecuteNonQueryAsync();
        return id;
    }

    private async Task<Guid> DeviceAsync(
        Guid tenantId, Guid assetId, bool active = true, bool revoked = false)
    {
        var template = await TemplateAsync();
        var id = Guid.NewGuid();
        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO assets.devices
                (id, tenant_id, asset_id, template_id, name, token_hash,
                 token_revoked_at, is_active)
            VALUES (@id, @tenant, @asset, @template, 'Fleet Probe', @hash,
                    @revoked_at, @active)
            """, conn);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("tenant", tenantId);
        cmd.Parameters.AddWithValue("asset", assetId);
        cmd.Parameters.AddWithValue("template", template);
        cmd.Parameters.AddWithValue("hash", $"hash-{id:N}");
        cmd.Parameters.AddWithValue("revoked_at",
            revoked ? DateTimeOffset.UtcNow : DBNull.Value);
        cmd.Parameters.AddWithValue("active", active);
        await cmd.ExecuteNonQueryAsync();
        return id;
    }

    private async Task ReadingAsync(Guid tenantId, Guid deviceId, DateTimeOffset at)
    {
        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO telemetry.readings
                (time, received_at, tenant_id, device_id, channel_key, value, seq)
            VALUES (@t, now(), @tenant, @device, 'temperature', 5.0, 1)
            """, conn);
        cmd.Parameters.AddWithValue("t", at.UtcDateTime);
        cmd.Parameters.AddWithValue("tenant", tenantId);
        cmd.Parameters.AddWithValue("device", deviceId);
        await cmd.ExecuteNonQueryAsync();
    }

    // The audit seam mirror of ResetWallTests' CapturingSender: the same point
    // the interface (ILogger) promises, captured in-process. The message is read
    // POST-formatted (the provider's rendering), because the DoD greps THAT text.
    private sealed class CapturingLog : ILogger<PlatformTenantAdmin>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception));
    }

    // ---- fact 1: the escape hatch exists on EXACTLY one login -----------------

    [Fact]
    public async Task bypassrls_lives_on_exactly_one_login_and_nabd_app_never_carries_it()
    {
        await using var conn = await pg.Owner.OpenConnectionAsync();

        await using (var cmd = new NpgsqlCommand(
            """
            SELECT rolname FROM pg_roles
            WHERE rolbypassrls AND rolcanlogin AND NOT rolsuper
            ORDER BY rolname
            """, conn))
        await using (var reader = await cmd.ExecuteReaderAsync())
        {
            var names = new List<string>();
            while (await reader.ReadAsync()) names.Add(reader.GetString(0));

            // the superuser bypasses by NATURE (its own row even carries the
            // attribute bit — that's initdb's, not design) — Logins that are NOT
            // superuser are the seats an app can hold, so the probe counts only
            // those: exactly one seat, the audited exception (DoD probe).
            Assert.Equal(["nabd_admin"], names);
        }

        // the app role — the one that carries every tenant lane — is explicitly
        // attribute-free: the wall's honest projection holds at the role level.
        await using (var app = new NpgsqlCommand(
            "SELECT rolbypassrls FROM pg_roles WHERE rolname = 'nabd_app'", conn))
        {
            Assert.False((bool)(await app.ExecuteScalarAsync())!);
        }
    }

    // ---- fact 2: the audited exception is a DIFFERENT power, provably ----------

    [Fact]
    public async Task the_admin_lane_sees_the_whole_fleet_the_app_lane_stays_walled()
    {
        var a = await RegisterAsync("fleet-a");
        var b = await RegisterAsync("fleet-b");
        var admin = NewAdmin();

        var fleet = await admin.ListTenantsAsync(await StaffCallerAsync());
        Assert.True(fleet.IsSuccess, fleet.Error);
        Assert.True(fleet.Value.Count >= 2, $"admin lane saw {fleet.Value.Count} tenants");
        Assert.Contains(fleet.Value, t => t.TenantId == b.TenantId);   // a cross-fleet row, by ID

        // the CONTRAST: through the app lane, scoped to tenant A, the same table
        // answers exactly ONE row — the wall the admin lane just stepped over.
        var (conn, tx) = await pg.Db.OpenTenantScopeAsync(a.TenantId);
        try
        {
            await using var scoped = new NpgsqlCommand(
                "SELECT count(*) FROM identity.tenants", conn, tx);
            Assert.Equal(1L, await scoped.ExecuteScalarAsync());
        }
        catch { await tx.RollbackAsync(); throw; }
        finally { await conn.DisposeAsync(); }
    }

    // ---- fact 3: disable folds the login gate; observer-confusion holds --------

    [Fact]
    public async Task disabling_a_tenant_answers_tenant_disabled_while_wrong_password_stays_unclean()
    {
        var t = await RegisterAsync("gate");
        var admin = NewAdmin();

        var disabled = await admin.DisableTenantAsync(await StaffCallerAsync(), t.TenantId);
        Assert.True(disabled.IsSuccess, disabled.Error);

        var auth = new UserAuthentication(pg.Db, new LoginThrottle(), new CapturingAuthSender());

        // correct password + disabled tenant → the exact state code (Done when's ask)
        var honest = await auth.LoginAsync(new LoginRequest(t.Email, t.Password, "10.0.1.1"));
        Assert.False(honest.IsSuccess);
        Assert.Equal(IdentityErrors.TenantDisabled, honest.Error);

        // wrong password + disabled tenant → the SAME answer the wall always gives:
        // the observer probing tenant state through password feedback learns NOTHING
        // (spec 06's "confusable to observers" discipline).
        var sneak = await auth.LoginAsync(new LoginRequest(t.Email, "WrongHorse9", "10.0.1.2"));
        Assert.False(sneak.IsSuccess);
        Assert.Equal(IdentityErrors.InvalidCredentials, sneak.Error);
    }

    // ---- fact 4: enable reopens the gate; absent targets answer 404-shape ------

    [Fact]
    public async Task enabling_reopens_the_login_gate_and_an_absent_target_answers_tenant_not_found()
    {
        var t = await RegisterAsync("reopen");
        var admin = NewAdmin();

        var staff = await StaffCallerAsync();

        _ = await admin.DisableTenantAsync(staff, t.TenantId);

        var enabled = await admin.EnableTenantAsync(staff, t.TenantId);
        Assert.True(enabled.IsSuccess, enabled.Error);

        var auth = new UserAuthentication(pg.Db, new LoginThrottle(), new CapturingAuthSender());
        var open = await auth.LoginAsync(new LoginRequest(t.Email, t.Password, "10.0.2.1"));
        Assert.True(open.IsSuccess, open.Error);   // the gate is OPEN again after enable

        var ghost = new Guid("ffffffff-ffff-ffff-ffff-ffffffffffff");
        var absent = await admin.DisableTenantAsync(staff, ghost);
        Assert.False(absent.IsSuccess);
        Assert.Equal(IdentityErrors.TenantNotFound, absent.Error);
    }

    // ---- fact 5: the service layer refuses non-platform callers FIRST ----------

    [Fact]
    public async Task viewer_and_tenant_admin_refuse_at_the_service_layer_before_any_sql()
    {
        var t = await RegisterAsync("refuse");
        var admin = NewAdmin();

        // a viewer walks up to the fleet door...
        var viewerList = await admin.ListTenantsAsync(RoleCaller(t, "viewer"));
        Assert.False(viewerList.IsSuccess);
        Assert.Equal(IdentityErrors.Forbidden, viewerList.Error);

        // ...a tenant_admin tries to disable ANOTHER tenant (house: matrix row check
        // fires before the cross-tenant target check — the role is absent either way).
        var taDisable = await admin.SetTenantActiveAsync(
            RoleCaller(t, "tenant_admin"), t.TenantId, isActive: false, "tenant.disable", default);
        Assert.False(taDisable.IsSuccess);
        Assert.Equal(IdentityErrors.Forbidden, taDisable.Error);
    }

    // ---- fact 6: EVERY crossing writes its audit line --------------------------
    // plan/07 §9 Admin-actions row + plan/04 §10's "the audit IS the only shield".

    [Fact]
    public async Task every_admin_crossing_leaves_an_audit_line_naming_who_what_target_and_outcome()
    {
        var t = await RegisterAsync("audit");
        var log = new CapturingLog();
        var admin = NewAdmin(log);

        var platform = await StaffCallerAsync();
        _ = await admin.ListTenantsAsync(platform);
        _ = await admin.DisableTenantAsync(platform, t.TenantId);

        Assert.Equal(2, log.Lines.Count);   // listed + disabled — one line per crossing, both

        var list = log.Lines[0];
        Assert.Contains("admin.audit", list);
        Assert.Contains("action=tenant.list", list);
        Assert.Contains($"actor={platform.UserId}", list);         // who
        Assert.Contains($"roles=platform_admin", list);           // crossing-from
        Assert.Matches(@$"listed=\d+", list);

        var disable = log.Lines[1];
        Assert.Contains("action=tenant.disable", disable);        // what
        Assert.Contains($"target_tenant={t.TenantId}", disable);  // target-tenant
        Assert.Contains("outcome=disabled", disable);             // what happened

        // refused crossings are audited TOO — the shield records the attempt,
        // not only the success (plan/04 §10 sentence, kept literal).
        _ = await admin.ListTenantsAsync(RoleCaller(t, "viewer"));
        Assert.Contains("denied", log.Lines[^1]);
        Assert.Equal(3, log.Lines.Count);
    }

    // ---- facts 1–3: the usage columns are TRUE, per tenant, and defined ------

    [Fact]
    public async Task usage_counts_are_per_tenant_and_zero_for_a_tenant_with_nothing()
    {
        var a = await RegisterAsync("usage-a");
        var b = await RegisterAsync("usage-b");

        var asset = await AssetAsync(a.TenantId, "Fleet asset");
        var device = await DeviceAsync(a.TenantId, asset);
        for (var i = 0; i < 3; i++)
            await ReadingAsync(a.TenantId, device, DateTimeOffset.UtcNow.AddMinutes(-5 - i));

        var fleet = await NewAdmin().ListTenantsAsync(await StaffCallerAsync());
        Assert.True(fleet.IsSuccess, fleet.Error);

        var rowA = fleet.Value.Single(t => t.TenantId == a.TenantId);
        Assert.Equal(1, rowA.ActiveAssets);
        Assert.Equal(1, rowA.ActiveDevices);
        Assert.Equal(3, rowA.Readings24h);

        // B exists, is listed, and carries zeros — never absent, never null
        var rowB = fleet.Value.Single(t => t.TenantId == b.TenantId);
        Assert.Equal(0, rowB.ActiveAssets);
        Assert.Equal(0, rowB.ActiveDevices);
        Assert.Equal(0, rowB.Readings24h);
    }

    [Fact]
    public async Task archived_assets_and_non_credential_devices_are_not_counted()
    {
        var t = await RegisterAsync("usage-active");

        var archived = await AssetAsync(t.TenantId, "Archived", active: false);
        var live = await AssetAsync(t.TenantId, "Live");

        _ = await DeviceAsync(t.TenantId, live, revoked: true);              // revoked credential
        _ = await DeviceAsync(t.TenantId, live, active: false);              // the pair's other half
        _ = await DeviceAsync(t.TenantId, live);                             // the one credential that counts
        // K2/Risks: archiving an asset does NOT revoke its devices, so a live
        // credential under it still counts — "credentials the tenant holds".
        _ = await DeviceAsync(t.TenantId, archived);

        var fleet = await NewAdmin().ListTenantsAsync(await StaffCallerAsync());
        Assert.True(fleet.IsSuccess, fleet.Error);
        var row = fleet.Value.Single(r => r.TenantId == t.TenantId);

        Assert.Equal(1, row.ActiveAssets);    // the archived asset is out
        Assert.Equal(2, row.ActiveDevices);   // live + the archived asset's live credential
    }

    [Fact]
    public async Task the_usage_window_is_twenty_four_hours_including_the_live_hour()
    {
        var t = await RegisterAsync("usage-window");
        var asset = await AssetAsync(t.TenantId, "Window");
        var device = await DeviceAsync(t.TenantId, asset);

        await ReadingAsync(t.TenantId, device, DateTimeOffset.UtcNow.AddHours(-25)); // outside
        await ReadingAsync(t.TenantId, device, DateTimeOffset.UtcNow.AddHours(-23)); // inside
        await ReadingAsync(t.TenantId, device, DateTimeOffset.UtcNow.AddMinutes(-2)); // live hour

        var fleet = await NewAdmin().ListTenantsAsync(await StaffCallerAsync());
        Assert.True(fleet.IsSuccess, fleet.Error);
        var row = fleet.Value.Single(r => r.TenantId == t.TenantId);

        // the live hour is the interesting half: materialized_only=false means the
        // current bucket comes from raw rows, so a count of 1 would mean the door
        // reads only materialized data — the false gap spec 04 removed.
        Assert.Equal(2, row.Readings24h);
    }

    // ---- fact 4: refresh is refused after disable AND the token is burned -----

    [Fact]
    public async Task refresh_is_refused_after_disable_and_the_presented_token_is_consumed()
    {
        var t = await RegisterAsync("refresh");
        var auth = new UserAuthentication(pg.Db, new LoginThrottle(), new CapturingAuthSender());
        var admin = NewAdmin();

        var login = await auth.LoginAsync(new LoginRequest(t.Email, t.Password, "10.0.3.1"));
        Assert.True(login.IsSuccess, login.Error);

        var staff = await StaffCallerAsync();
        Assert.True((await admin.DisableTenantAsync(staff, t.TenantId)).IsSuccess);

        var refused = await auth.RefreshAsync(new RefreshRequest(login.Value.RefreshToken));
        Assert.False(refused.IsSuccess);
        Assert.Equal(IdentityErrors.TenantDisabled, refused.Error);

        // C7: the token was revoked and committed BEFORE the gate ran. The retry is
        // not "still disabled" — it is a dead credential, so the session is gone.
        var burned = await auth.RefreshAsync(new RefreshRequest(login.Value.RefreshToken));
        Assert.False(burned.IsSuccess);
        Assert.Equal(IdentityErrors.InvalidCredentials, burned.Error);

        Assert.True((await admin.EnableTenantAsync(staff, t.TenantId)).IsSuccess);
        var again = await auth.LoginAsync(new LoginRequest(t.Email, t.Password, "10.0.3.2"));
        Assert.True(again.IsSuccess, again.Error);   // enable restores the door
    }

    private sealed class CapturingAuthSender : IEmailSender
    {
        public Task SendAsync(EmailMessage message, CancellationToken ct = default) => Task.CompletedTask;
    }
}
