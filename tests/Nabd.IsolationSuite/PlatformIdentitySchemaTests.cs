namespace Nabd.IsolationSuite;

using Npgsql;
using Xunit;
using Nabd.Identity;
using Nabd.Identity.Contracts;

/// <summary>
/// P5 spec 09b S1 — the schema facts: one table, two realms. These four properties are what every
/// later slice writes code against, so they are asserted against the real migration files, never a
/// paraphrase (the fixture applies db/migrations verbatim).
/// </summary>
public sealed class PlatformIdentitySchemaTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static string Token() => Guid.NewGuid().ToString("N")[..12].ToLowerInvariant();

    private async Task<(Guid TenantId, Guid AdminId)> RegisterAsync(string email, string slug)
    {
        var registration = new TenantRegistration(pg.Db);
        var result = await registration.RegisterTenantAsync(new RegisterTenantRequest(
            Name: $"Suite {slug}",
            Slug: slug,
            AdminEmail: email,
            AdminDisplayName: "Suite Tenant Admin",
            AdminPassword: "CorrectHorse1",
            AdminLocale: "en"));
        Assert.True(result.IsSuccess, $"registration failed with: {result.Error}");
        return (result.Value.Tenant.TenantId, result.Value.AdminUser.UserId);
    }

    // T1.1
    [Fact]
    public async Task user_tenant_id_is_nullable()
    {
        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT is_nullable FROM information_schema.columns
            WHERE table_schema = 'identity' AND table_name = 'users' AND column_name = 'tenant_id'
            """, conn);

        Assert.Equal("YES", await cmd.ExecuteScalarAsync() as string);
    }

    // T1.2
    [Fact]
    public async Task one_email_is_one_account_across_both_realms()
    {
        var email = $"{Token()}-one-address@suite.test";

        var staffId = await pg.CreatePlatformAdminAsync(email, "CorrectHorse1");

        // The staff row exists first; a customer registration for the same address must fail.
        var registration = new TenantRegistration(pg.Db);
        var second = await registration.RegisterTenantAsync(new RegisterTenantRequest(
            Name: "Suite One Address",
            Slug: $"suite-one-address-{Token()}",
            AdminEmail: email,
            AdminDisplayName: "Would-Be Customer",
            AdminPassword: "CorrectHorse1",
            AdminLocale: "en"));

        Assert.False(second.IsSuccess);
        Assert.Equal(IdentityErrors.EmailTaken, second.Error);

        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(
            "SELECT count(*) FROM identity.users WHERE email = @email", conn);
        cmd.Parameters.AddWithValue("email", email);

        Assert.Equal(1L, (long)(await cmd.ExecuteScalarAsync())!);   // exactly one account, ever
        Assert.NotEqual(Guid.Empty, staffId);
    }

    // T1.3
    [Fact]
    public async Task the_same_email_twice_is_refused_whatever_the_realm()
    {
        // tenant realm: the email already held by a live customer
        var customerEmail = $"{Token()}-dup-customer@suite.test";
        var (tenantId, _) = await RegisterAsync(customerEmail, $"suite-dup-{Token()}");

        var otherTenant = Guid.NewGuid();
        await using var conn = await pg.Owner.OpenConnectionAsync();

        await using (var tenant = new NpgsqlCommand("""
            INSERT INTO identity.tenants (id, name, locale, is_active, plan_ref, slug)
            VALUES (@id, 'Suite Dup Other', 'en', true, 'starter', @slug)
            """, conn))
        {
            tenant.Parameters.AddWithValue("id", otherTenant);
            tenant.Parameters.AddWithValue("slug", $"suite-dup-other-{otherTenant:N}");
            await tenant.ExecuteNonQueryAsync();
        }

        var tenantDup = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var insert = new NpgsqlCommand("""
                INSERT INTO identity.users (id, tenant_id, email, display_name, locale, password_hash)
                VALUES (@id, @tenant, @email, 'Duplicate', 'en', 'x')
                """, conn);
            insert.Parameters.AddWithValue("id", Guid.NewGuid());
            insert.Parameters.AddWithValue("tenant", otherTenant);
            insert.Parameters.AddWithValue("email", customerEmail);
            await insert.ExecuteNonQueryAsync();
        });
        Assert.Equal("23505", tenantDup.SqlState);
        Assert.Equal("uq_users_email", tenantDup.ConstraintName);
        Assert.NotEqual(Guid.Empty, tenantId);

        // platform realm: a staff row cannot take an address a customer already holds
        var staffDup = await Assert.ThrowsAsync<PostgresException>(async () =>
            await pg.CreatePlatformAdminAsync(customerEmail, "CorrectHorse1"));
        Assert.Equal("23505", staffDup.SqlState);
        Assert.Equal("uq_users_email", staffDup.ConstraintName);
    }

    // T1.5
    [Fact]
    public async Task one_account_holds_one_role()
    {
        var (tenantId, adminId) = await RegisterAsync("one-role@suite.test", "suite-one-role");

        await using var conn = await pg.Owner.OpenConnectionAsync();
        var ex = await Assert.ThrowsAsync<PostgresException>(async () =>
        {
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO identity.user_roles (user_id, role_code, tenant_id)
                VALUES (@user, 'viewer', @tenant)
                """, conn);
            cmd.Parameters.AddWithValue("user", adminId);
            cmd.Parameters.AddWithValue("tenant", tenantId);
            await cmd.ExecuteNonQueryAsync();
        });

        Assert.Equal("23505", ex.SqlState);
        Assert.Equal("uq_user_roles_one_per_user", ex.ConstraintName);
    }

    // T1.6
    [Fact]
    public async Task a_staff_row_is_invisible_under_any_tenant_scope()
    {
        var staffId = await pg.CreatePlatformAdminAsync("staff-invisible@suite.test", "CorrectHorse1");
        var (tenantId, _) = await RegisterAsync("scope-tenant@suite.test", "suite-scope-tenant");

        var (conn, tx) = await pg.Db.OpenTenantScopeAsync(tenantId);
        await using (conn)
        await using (tx)
        {
            await using var cmd = new NpgsqlCommand(
                "SELECT count(*) FROM identity.users WHERE id = @id", conn, tx);
            cmd.Parameters.AddWithValue("id", staffId);
            Assert.Equal(0L, (long)(await cmd.ExecuteScalarAsync())!);
        }
    }

    // T1.7
    [Fact]
    public async Task a_customer_row_is_invisible_under_another_users_scope()
    {
        var (tenantId, userA) = await RegisterAsync("user-a@suite.test", "suite-user-scope");
        var userB = Guid.NewGuid();

        await using (var owner = await pg.Owner.OpenConnectionAsync())
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO identity.users (id, tenant_id, email, display_name, locale, password_hash)
            VALUES (@id, @tenant, 'user-b@suite.test', 'User B', 'en', 'x')
            """, owner))
        {
            insert.Parameters.AddWithValue("id", userB);
            insert.Parameters.AddWithValue("tenant", tenantId);
            await insert.ExecuteNonQueryAsync();
        }

        await using var conn = await pg.Db.OpenPreAuthConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        // a scope that is NOT A's tenant: only the self branch can reveal a row.
        await using (var scope = new NpgsqlCommand("""
            SELECT set_config('app.current_user', @user, true),
                   set_config('app.current_tenant', @other, true)
            """, conn, tx))
        {
            scope.Parameters.AddWithValue("user", userA.ToString());
            scope.Parameters.AddWithValue("other", Guid.NewGuid().ToString());
            await scope.ExecuteNonQueryAsync();
        }

        async Task<long> CountAsync(Guid id)
        {
            await using var cmd = new NpgsqlCommand(
                "SELECT count(*) FROM identity.users WHERE id = @id", conn, tx);
            cmd.Parameters.AddWithValue("id", id);
            return (long)(await cmd.ExecuteScalarAsync())!;
        }

        Assert.Equal(1L, await CountAsync(userA));   // its own row
        Assert.Equal(0L, await CountAsync(userB));   // the other user's row

        await tx.CommitAsync();
    }

    // T1.9
    [Fact]
    public async Task d2_is_structural_no_second_user_or_grant_table()
    {
        await using var conn = await pg.Owner.OpenConnectionAsync();

        await using (var grants = new NpgsqlCommand(
            "SELECT to_regclass('identity.platform_grants') IS NULL", conn))
            Assert.True((bool)(await grants.ExecuteScalarAsync())!);

        await using (var hashTables = new NpgsqlCommand("""
            SELECT string_agg(table_name, ',' ORDER BY table_name)
            FROM information_schema.columns
            WHERE table_schema = 'identity' AND column_name = 'password_hash'
            """, conn))
            Assert.Equal("users", await hashTables.ExecuteScalarAsync() as string);
    }

    // T1.10
    [Fact]
    public async Task the_lookup_resolves_the_row_and_its_realm_from_the_address_alone()
    {
        var staffEmail = $"{Token()}-staff-lookup@suite.test";
        var customerEmail = $"{Token()}-customer-lookup@suite.test";

        var staffId = await pg.CreatePlatformAdminAsync(staffEmail, "CorrectHorse1");
        var (tenantId, customerId) = await RegisterAsync(customerEmail, $"suite-lookup-{Token()}");

        await using var conn = await pg.Db.OpenPreAuthConnectionAsync();

        async Task<(Guid UserId, Guid? TenantId)> LookupAsync(string email)
        {
            await using var cmd = new NpgsqlCommand(
                "SELECT user_id, tenant_id FROM identity.find_login_user(@email)", conn);
            cmd.Parameters.AddWithValue("email", email);

            await using var reader = await cmd.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            var userId = reader.GetGuid(0);
            var tenant = reader.IsDBNull(1) ? (Guid?)null : reader.GetGuid(1);
            Assert.False(await reader.ReadAsync());          // exactly one row
            return (userId, tenant);
        }

        var staff = await LookupAsync(staffEmail);
        Assert.Equal(staffId, staff.UserId);
        Assert.Null(staff.TenantId);                         // the row names the staff realm

        var customer = await LookupAsync(customerEmail);
        Assert.Equal(customerId, customer.UserId);
        Assert.Equal(tenantId, customer.TenantId);
    }
}
