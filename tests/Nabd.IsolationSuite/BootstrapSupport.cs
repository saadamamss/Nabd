namespace Nabd.IsolationSuite;

using Npgsql;
using Nabd.Identity;

// P5 spec 09b S6 — shared helpers for the bootstrap facts.
internal static class BootstrapSql
{
    /// <summary>The demo tenant S6 step 4 removes; the same id lives in scripts/purge-demo-tenant.sql.</summary>
    public const string FakeTenantId = "943a59f9-b440-40fe-abef-c7d813b51249";

    /// <summary>
    /// Calls the one-shot door as the APP (the tool's own lane). NULL = created;
    /// a string = the house code the function returned.
    /// </summary>
    public static async Task<string?> CreateAsync(
        IdentityDb db, Guid userId, string email, string name, string locale, string hash,
        CancellationToken ct = default)
    {
        await using var conn = await db.OpenPreAuthConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT identity.bootstrap_platform_admin(@u, @e, @n, @l, @h)
            """, conn);
        cmd.Parameters.AddWithValue("u", userId);
        cmd.Parameters.AddWithValue("e", email);
        cmd.Parameters.AddWithValue("n", name);
        cmd.Parameters.AddWithValue("l", locale);
        cmd.Parameters.AddWithValue("h", hash);

        var raw = await cmd.ExecuteScalarAsync(ct);
        return raw is null or DBNull ? null : (string)raw;
    }
}

internal static class PurgeScript
{
    /// <summary>Runs the owner's purge script EXACTLY as it ships (one atomic DO block).</summary>
    public static async Task RunAsync(PostgresFixture pg, CancellationToken ct = default)
    {
        var sql = await File.ReadAllTextAsync(
            Path.Combine(RepoPaths.Scripts(), "purge-demo-tenant.sql"), ct);
        await using var conn = await pg.Owner.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>The demo tenant + its one user, seeded as the owner (RLS hides them from the app).</summary>
    public static async Task SeedDemoTenantAsync(
        PostgresFixture pg, Guid userId, string email, CancellationToken ct = default)
    {
        await using var conn = await pg.Owner.OpenConnectionAsync(ct);
        await using (var tenant = new NpgsqlCommand("""
            INSERT INTO identity.tenants (id, name, slug) VALUES (@t, 'Demo', 'demo-fake')
            """, conn))
        {
            tenant.Parameters.AddWithValue("t", Guid.Parse(BootstrapSql.FakeTenantId));
            await tenant.ExecuteNonQueryAsync(ct);
        }
        await using var user = new NpgsqlCommand("""
            INSERT INTO identity.users (id, tenant_id, email, display_name, locale, password_hash)
            VALUES (@u, @t, @e, 'Demo Admin', 'en', NULL)
            """, conn);
        user.Parameters.AddWithValue("u", userId);
        user.Parameters.AddWithValue("t", Guid.Parse(BootstrapSql.FakeTenantId));
        user.Parameters.AddWithValue("e", email);
        await user.ExecuteNonQueryAsync(ct);
    }
}

internal static class RepoPaths
{
    /// <summary>The real repo root (walk parents until scripts/ exists — never a copy).</summary>
    public static string Scripts()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "scripts")))
            dir = dir.Parent;
        if (dir is null) throw new InvalidOperationException("scripts/ not found above the test output directory.");
        return Path.Combine(dir.FullName, "scripts");
    }

    /// <summary>The real migration directory — a fact that re-runs a shipped file uses it, never a copy.</summary>
    public static string Migrations()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "db", "migrations")))
            dir = dir.Parent;
        if (dir is null) throw new InvalidOperationException("db/migrations not found above the test output directory.");
        return Path.Combine(dir.FullName, "db", "migrations");
    }
}
