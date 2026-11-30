namespace Nabd.IsolationSuite;

using Microsoft.Extensions.Logging;
using Nabd.Identity;
using Nabd.Identity.Contracts;
using Npgsql;
using Xunit;

// P5 spec 09b S4 — the platform user manager: S4a's list + create, S4b's role/locale/delete
// and the realm-scoped email rule.
//
// T4.1/T4.3/T4.4/T4.9 speak through the real service on the real app lane; T4.2 calls
// the definer function DIRECTLY with a customer id, because the fact is that the DB
// refuses even when no C# runs. Every write is asserted on the owner lane afterwards,
// so "it landed in B" is a row, not the service's own echo.

public sealed class PlatformUsersTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static string Uid() => Guid.NewGuid().ToString("N")[..12].ToLowerInvariant();

    private sealed record Reg(TenantRegistrationResult Value, string Email)
    {
        public Guid TenantId => Value.Tenant.TenantId;
        public Guid AdminUserId => Value.AdminUser.UserId;
    }

    private async Task<Reg> RegisterAsync(string label)
    {
        var email = $"{Uid()}-{label}@wall.test";
        var registration = new TenantRegistration(pg.Db);
        var result = await registration.RegisterTenantAsync(new RegisterTenantRequest(
            Name: $"Platform users {label}",
            Slug: $"pu-{label}-{Uid()}",
            AdminEmail: email,
            AdminDisplayName: $"{label} Admin",
            AdminPassword: "CorrectHorse1!",
            AdminLocale: "en"));
        Assert.True(result.IsSuccess, $"SETUP failed (registration): {result.Error}");
        return new Reg(result.Value, email);
    }

    /// <summary>A real staff row (tenant_id IS NULL) carried as the typed platform caller.</summary>
    private async Task<PlatformCaller> StaffCallerAsync() =>
        new(await pg.CreatePlatformAdminAsync($"staff-{Uid()}@wall.test", password: null),
            ["platform_admin"]);

    private UserManagement NewService(ILogger<UserManagement>? log = null) => new(pg.Db, log);

    private async Task<long> OwnerCountAsync(string sql, params (string Name, object Value)[] args)
    {
        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    private sealed class CapturingLog : ILogger<UserManagement>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception));
    }

    // ---- T4.1: the fleet list spans tenants and `total` is the true count ----------

    [Fact]
    public async Task fleet_list_returns_two_tenants_and_the_true_total()
    {
        var a = await RegisterAsync("list-a");
        var b = await RegisterAsync("list-b");
        var staff = await StaffCallerAsync();

        var page = await NewService().ListUsersAsync(staff, "tenant", limit: 1, offset: 0);
        Assert.True(page.IsSuccess, page.Error);
        Assert.Single(page.Value.Items);                       // the page is 1 row...

        var trueTotal = await OwnerCountAsync(
            "SELECT count(*) FROM identity.users WHERE tenant_id IS NOT NULL");
        Assert.Equal(trueTotal, page.Value.Total);             // ...the total is the fleet

        var all = await NewService().ListUsersAsync(staff, "tenant", limit: 200, offset: 0);
        Assert.True(all.IsSuccess, all.Error);
        var tenants = all.Value.Items.Select(r => r.TenantId).Distinct().ToList();
        Assert.True(tenants.Count >= 2, $"expected ≥ 2 tenants, saw {tenants.Count}");
        Assert.Contains(a.TenantId, tenants);
        Assert.Contains(b.TenantId, tenants);
        Assert.All(all.Value.Items, r => Assert.NotNull(r.TenantId));   // realm=tenant only
    }

    // ---- T4.2: the DB self-guard — a customer id returns ZERO rows ------------------

    [Fact]
    public async Task the_function_returns_zero_rows_for_a_customer_actor()
    {
        var a = await RegisterAsync("guard");
        var staff = await StaffCallerAsync();

        async Task<long> ProbeAsync(Guid actor)
        {
            await using var conn = await pg.Db.OpenPlatformConnectionAsync();
            await using var cmd = new NpgsqlCommand(
                "SELECT count(*) FROM identity.platform_list_users(@actor, 'tenant', 50, 0)", conn);
            cmd.Parameters.AddWithValue("actor", actor);
            return (long)(await cmd.ExecuteScalarAsync())!;
        }

        Assert.Equal(0L, await ProbeAsync(a.AdminUserId));   // no C# in the path, still 0
        Assert.True(await ProbeAsync(staff.UserId) > 0L);    // the staff row sees the fleet
    }

    // ---- T4.3: create lands in the named tenant, one role row, one audit line -------

    [Fact]
    public async Task create_lands_in_the_named_tenant_with_one_role_and_one_audit_line()
    {
        var b = await RegisterAsync("create-b");
        var staff = await StaffCallerAsync();
        var log = new CapturingLog();

        var email = $"created-{Uid()}@wall.test";
        var created = await NewService(log).CreateUserAsync(staff, new PlatformNewUserRequest(
            TenantId: b.TenantId,
            Email: email,
            DisplayName: "Cross Created",
            RoleCode: "viewer",
            Password: "CorrectHorse1!",
            Locale: "ar"));

        Assert.True(created.IsSuccess, created.Error);
        Assert.Equal(b.TenantId, created.Value.TenantId);
        Assert.Equal("viewer", created.Value.Role);
        Assert.Equal("ar", created.Value.Locale);

        Assert.Equal(1L, await OwnerCountAsync(
            "SELECT count(*) FROM identity.users WHERE email = @e AND tenant_id = @t",
            ("e", email), ("t", b.TenantId)));
        Assert.Equal(1L, await OwnerCountAsync(
            "SELECT count(*) FROM identity.user_roles WHERE user_id = @u AND role_code = 'viewer'",
            ("u", created.Value.UserId)));

        Assert.Single(log.Lines);
        var line = log.Lines[0];
        Assert.Contains("platform.audit", line);
        Assert.Contains($"actor={staff.UserId}", line);
        Assert.Contains("actor_tenant=-", line);
        Assert.Contains("roles=platform_admin", line);
        Assert.Contains("action=user.create.all", line);
        Assert.Contains($"target_tenant={b.TenantId}", line);
        Assert.Contains("outcome=created", line);
    }

    // ---- T4.4: platform_admin is refused by the service AND by the CHECK -----------

    [Fact]
    public async Task create_with_platform_admin_is_refused_by_the_service_and_the_check()
    {
        var b = await RegisterAsync("noplat");
        var staff = await StaffCallerAsync();
        var log = new CapturingLog();
        var email = $"noplat-{Uid()}@wall.test";

        var refused = await NewService(log).CreateUserAsync(staff, new PlatformNewUserRequest(
            TenantId: b.TenantId,
            Email: email,
            DisplayName: "Should Not Exist",
            RoleCode: "platform_admin",
            Password: "CorrectHorse1!"));

        Assert.False(refused.IsSuccess);
        Assert.Equal(IdentityErrors.RoleUnknown, refused.Error);
        Assert.Equal(0L, await OwnerCountAsync(
            "SELECT count(*) FROM identity.users WHERE email = @e", ("e", email)));

        // exactly one line, and it does not claim a creation happened
        Assert.Single(log.Lines);
        Assert.Contains("outcome=denied", log.Lines[0]);

        // the DB belt: a tenant role row can never carry the platform code (0036).
        // A fresh user, so the one-role index cannot be the thing that fires.
        var spare = Guid.NewGuid();
        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using (var user = new NpgsqlCommand("""
            INSERT INTO identity.users (id, tenant_id, email, display_name, locale, password_hash)
            VALUES (@id, @t, @e, 'Spare', 'en', NULL)
            """, conn))
        {
            user.Parameters.AddWithValue("id", spare);
            user.Parameters.AddWithValue("t", b.TenantId);
            user.Parameters.AddWithValue("e", $"spare-{Uid()}@wall.test");
            await user.ExecuteNonQueryAsync();
        }

        await using var cmd = new NpgsqlCommand("""
            INSERT INTO identity.user_roles (user_id, role_code, tenant_id)
            VALUES (@u, 'platform_admin', @t)
            """, conn);
        cmd.Parameters.AddWithValue("u", spare);
        cmd.Parameters.AddWithValue("t", b.TenantId);

        var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
        Assert.Equal("23514", ex.SqlState);
        Assert.Equal("user_roles_not_platform", ex.ConstraintName);
    }

    // ---- T4.9: limit is clamped in SQL; a negative offset means 0 ------------------

    [Fact]
    public async Task limit_is_clamped_and_a_negative_offset_means_zero()
    {
        var bulk = await RegisterAsync("clamp");
        var staff = await StaffCallerAsync();
        var tag = Uid();

        try
        {
            await using (var conn = await pg.Owner.OpenConnectionAsync())
            await using (var seed = new NpgsqlCommand("""
                INSERT INTO identity.users (id, tenant_id, email, display_name, locale, password_hash)
                SELECT gen_random_uuid(), @t, 'bulk-' || i || '-' || @tag || '@wall.test',
                       'Bulk ' || i, 'en', NULL
                  FROM generate_series(1, 201) AS i
                """, conn))
            {
                seed.Parameters.AddWithValue("t", bulk.TenantId);
                seed.Parameters.AddWithValue("tag", tag);
                await seed.ExecuteNonQueryAsync();
            }

            var zero = await NewService().ListUsersAsync(staff, "tenant", limit: 0, offset: 0);
            Assert.True(zero.IsSuccess, zero.Error);
            Assert.Single(zero.Value.Items);                        // 0 → 1

            var big = await NewService().ListUsersAsync(staff, "tenant", limit: 500, offset: 0);
            Assert.True(big.IsSuccess, big.Error);
            Assert.Equal(200, big.Value.Items.Count);               // 500 → 200
            Assert.True(big.Value.Total > 200);

            var first = await NewService().ListUsersAsync(staff, "tenant", limit: 1, offset: 0);
            var negative = await NewService().ListUsersAsync(staff, "tenant", limit: 1, offset: -5);
            Assert.True(first.IsSuccess, first.Error);
            Assert.True(negative.IsSuccess, negative.Error);
            Assert.Equal(first.Value.Items[0].UserId, negative.Value.Items[0].UserId);  // -5 → 0
        }
        finally
        {
            // Leave the fleet small: T4.1 reads one 200-row page and asserts it spans two
            // tenants, so the clamp's 201 seeded rows must not outlive this fact.
            await using var conn = await pg.Owner.OpenConnectionAsync();
            await using var clean = new NpgsqlCommand(
                "DELETE FROM identity.users WHERE tenant_id = @t AND email LIKE 'bulk-%'", conn);
            clean.Parameters.AddWithValue("t", bulk.TenantId);
            await clean.ExecuteNonQueryAsync();
        }
    }

    // ---- T4.10: a page past the end still carries the TRUE total ---------------------
    // A window count dies with an empty page, so the count rides on its own row: the UI
    // must be able to say "page 4 of 40", never "the fleet is empty".

    [Fact]
    public async Task an_offset_past_the_end_returns_no_rows_and_the_true_total()
    {
        await RegisterAsync("past-end");                        // the fleet is never empty here
        var staff = await StaffCallerAsync();

        var trueTotal = await OwnerCountAsync(
            "SELECT count(*) FROM identity.users WHERE tenant_id IS NOT NULL");
        Assert.True(trueTotal > 0);

        var page = await NewService().ListUsersAsync(
            staff, "tenant", limit: 50, offset: (int)trueTotal + 1_000);

        Assert.True(page.IsSuccess, page.Error);
        Assert.Empty(page.Value.Items);                         // past the last row...
        Assert.Equal(trueTotal, page.Value.Total);              // ...and the count survives
    }

    // ---- T4.5: the last tenant_admin cannot be demoted, through the platform door ---------
    // The guard moved WITH the body into the shared core, so the staff lane inherits the
    // tenant lane's rule instead of re-implementing it (and getting it wrong).

    [Fact]
    public async Task demoting_the_last_tenant_admin_is_refused_and_a_second_admin_unlocks_it()
    {
        var a = await RegisterAsync("demote");
        var staff = await StaffCallerAsync();
        var log = new CapturingLog();
        var svc = NewService(log);

        var refused = await svc.SetRoleAsync(staff, a.TenantId, a.AdminUserId, "viewer");
        Assert.False(refused.IsSuccess);
        Assert.Equal(IdentityErrors.LastAdmin, refused.Error);
        Assert.Equal(1L, await OwnerCountAsync(
            "SELECT count(*) FROM identity.user_roles WHERE user_id = @u AND role_code = 'tenant_admin'",
            ("u", a.AdminUserId)));

        // ONE line, and it says denied — a refused demotion does not read as role_set.
        Assert.Single(log.Lines);
        Assert.Contains("action=user.role.set.all", log.Lines[0]);
        Assert.Contains($"target_tenant={a.TenantId}", log.Lines[0]);
        Assert.Contains($"target_user={a.AdminUserId}", log.Lines[0]);
        Assert.Contains("outcome=denied", log.Lines[0]);

        // the guard counts admins, not intent: a second tenant_admin makes the same call legal
        var second = await svc.CreateUserAsync(staff, new PlatformNewUserRequest(
            TenantId: a.TenantId, Email: $"second-admin-{Uid()}@wall.test",
            DisplayName: "Second Admin", RoleCode: "tenant_admin", Password: "CorrectHorse1!"));
        Assert.True(second.IsSuccess, second.Error);

        var allowed = await svc.SetRoleAsync(staff, a.TenantId, a.AdminUserId, "viewer");
        Assert.True(allowed.IsSuccess, allowed.Error);
        Assert.Equal("viewer", allowed.Value.Role);
        Assert.Contains("outcome=role_set", log.Lines[^1]);
        Assert.Equal(1L, await OwnerCountAsync(
            "SELECT count(*) FROM identity.user_roles WHERE user_id = @u AND role_code = 'viewer'",
            ("u", a.AdminUserId)));
    }

    // ---- T4.6: delete refuses the last admin; another user goes with its sessions ---------

    [Fact]
    public async Task deleting_the_last_tenant_admin_is_refused_and_another_user_cascades_its_sessions()
    {
        var b = await RegisterAsync("delete-guard");
        var staff = await StaffCallerAsync();
        var svc = NewService();

        var refused = await svc.DeleteUserAsync(staff, b.TenantId, b.AdminUserId);
        Assert.False(refused.IsSuccess);
        Assert.Equal(IdentityErrors.LastAdmin, refused.Error);
        Assert.Equal(1L, await OwnerCountAsync(
            "SELECT count(*) FROM identity.users WHERE id = @u", ("u", b.AdminUserId)));

        var viewer = await svc.CreateUserAsync(staff, new PlatformNewUserRequest(
            TenantId: b.TenantId, Email: $"victim-{Uid()}@wall.test",
            DisplayName: "Victim", RoleCode: "viewer", Password: "CorrectHorse1!"));
        Assert.True(viewer.IsSuccess, viewer.Error);

        // a LIVE session — the delete must take it with the user (FK CASCADE, 0004)
        await using (var conn = await pg.Owner.OpenConnectionAsync())
        await using (var session = new NpgsqlCommand("""
            INSERT INTO identity.refresh_tokens (user_id, token_hash, expires_at)
            VALUES (@u, @h, now() + interval '7 days')
            """, conn))
        {
            session.Parameters.AddWithValue("u", viewer.Value.UserId);
            session.Parameters.AddWithValue("h", $"t4-6-{Uid()}");
            await session.ExecuteNonQueryAsync();
        }

        var deleted = await svc.DeleteUserAsync(staff, b.TenantId, viewer.Value.UserId);
        Assert.True(deleted.IsSuccess, deleted.Error);
        Assert.Equal(0L, await OwnerCountAsync(
            "SELECT count(*) FROM identity.users WHERE id = @u", ("u", viewer.Value.UserId)));
        Assert.Equal(0L, await OwnerCountAsync(
            "SELECT count(*) FROM identity.refresh_tokens WHERE user_id = @u", ("u", viewer.Value.UserId)));
    }

    // ---- T4.7: a STAFF row is unreachable through these doors (wrong realm) --------------
    // The write runs on the tenant lane under RLS, so the staff row is invisible to every
    // statement the core makes — the answer is user_not_found, not a 403 that confirms
    // the id exists in another realm.

    [Fact]
    public async Task a_staff_row_is_unreachable_through_the_platform_user_doors()
    {
        var a = await RegisterAsync("realm-guard");
        var staff = await StaffCallerAsync();
        var peerStaffId = await pg.CreatePlatformAdminAsync($"peer-{Uid()}@wall.test", password: null);
        var svc = NewService();

        Assert.Equal(IdentityErrors.UserNotFound,
            (await svc.SetRoleAsync(staff, a.TenantId, peerStaffId, "viewer")).Error);
        Assert.Equal(IdentityErrors.UserNotFound,
            (await svc.SetLocaleAsync(staff, a.TenantId, peerStaffId, "ar")).Error);
        Assert.Equal(IdentityErrors.UserNotFound,
            (await svc.DeleteUserAsync(staff, a.TenantId, peerStaffId)).Error);

        Assert.Equal(1L, await OwnerCountAsync(
            "SELECT count(*) FROM identity.users WHERE id = @u AND tenant_id IS NULL", ("u", peerStaffId)));
    }

    // ---- T4.8: one address, two realms — three legs through the real doors ---------------
    // The check now filters `tenant_id IS NOT NULL`, which is the partial index's own
    // predicate. RLS already hides the other realm on these connections, so this fact is a
    // pin (the spec says so): it proves the RULE, and the index proves it survives a
    // skipped check.

    [Fact]
    public async Task a_staff_email_does_not_block_a_customer_and_a_customer_duplicate_still_does()
    {
        var leg1Email = $"shared-{Uid()}@wall.test";
        var leg2Email = $"door-{Uid()}@wall.test";
        await pg.CreatePlatformAdminAsync(leg1Email, password: null);
        await pg.CreatePlatformAdminAsync(leg2Email, password: null);

        // leg 1 — public registration with a staff-held email creates the tenant + admin row
        var registration = new TenantRegistration(pg.Db);
        var registered = await registration.RegisterTenantAsync(new RegisterTenantRequest(
            Name: "Shared email", Slug: $"shared-{Uid()}", AdminEmail: leg1Email,
            AdminDisplayName: "Shared", AdminPassword: "CorrectHorse1!", AdminLocale: "en"));
        Assert.True(registered.IsSuccess, registered.Error);
        Assert.Equal(leg1Email, registered.Value.AdminUser.Email);

        // leg 2 — the TENANT user door, same story in an existing tenant
        var b = await RegisterAsync("door-two");
        var tenantCaller = new CallerContext(b.AdminUserId, b.TenantId, ["tenant_admin"]);
        var created = await NewService().CreateUserAsync(tenantCaller, new NewUserRequest(
            TargetTenantId: b.TenantId, Email: leg2Email, DisplayName: "Tenant Door",
            Locale: "en", Password: "CorrectHorse1!", RoleCode: "viewer"));
        Assert.True(created.IsSuccess, created.Error);

        // leg 3a — the SAME customer email twice is still refused by the check
        var duplicate = await registration.RegisterTenantAsync(new RegisterTenantRequest(
            Name: "Duplicate", Slug: $"dup-{Uid()}", AdminEmail: leg1Email,
            AdminDisplayName: "Duplicate", AdminPassword: "CorrectHorse1!", AdminLocale: "en"));
        Assert.False(duplicate.IsSuccess);
        Assert.Equal(IdentityErrors.EmailTaken, duplicate.Error);

        // leg 3b — and the index refuses it even if the check is skipped (owner lane)
        var refusal = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var conn = await pg.Owner.OpenConnectionAsync();
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO identity.users (id, tenant_id, email, display_name, locale, password_hash)
                VALUES (gen_random_uuid(), @t, @e, 'Duplicate', 'en', NULL)
                """, conn);
            cmd.Parameters.AddWithValue("t", b.TenantId);
            cmd.Parameters.AddWithValue("e", leg1Email);
            await cmd.ExecuteNonQueryAsync();
        });
        Assert.Equal("23505", refusal.SqlState);
        Assert.Equal("uq_users_email_tenant", refusal.ConstraintName);
    }
}
