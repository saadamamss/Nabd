namespace Nabd.IsolationSuite;

using Microsoft.Extensions.Logging;
using Nabd.Identity;
using Nabd.Identity.Contracts;
using Npgsql;
using Xunit;

// P5 spec 09b S4a — the platform user manager, first two ops (list + create).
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
}
