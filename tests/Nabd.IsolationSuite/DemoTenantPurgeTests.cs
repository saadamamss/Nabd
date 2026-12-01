namespace Nabd.IsolationSuite;

using Npgsql;
using Xunit;

// P5 spec 09b S6 — T6.5: the owner's purge script, run as it ships, leaves the demo tenant
// and its user at ZERO. Own container: the script is about a fixed id and the whole table
// (MEMORY 99), and T6.6's guard fact seeds a dependent row that must not leak into this one.

public sealed class DemoTenantPurgeTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static string Uid() => Guid.NewGuid().ToString("N")[..12].ToLowerInvariant();

    private async Task<long> CountAsync(string sql, params (string Name, object Value)[] args)
    {
        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task purging_the_demo_tenant_leaves_zero_rows()
    {
        var userId = Guid.NewGuid();
        await PurgeScript.SeedDemoTenantAsync(pg, userId, $"demo-{Uid()}@wall.test");

        Assert.Equal(1L, await CountAsync(
            "SELECT count(*) FROM identity.users WHERE tenant_id = @t",
            ("t", Guid.Parse(BootstrapSql.FakeTenantId))));

        await PurgeScript.RunAsync(pg);

        Assert.Equal(0L, await CountAsync(
            "SELECT count(*) FROM identity.users WHERE tenant_id = @t",
            ("t", Guid.Parse(BootstrapSql.FakeTenantId))));
        Assert.Equal(0L, await CountAsync(
            "SELECT count(*) FROM identity.tenants WHERE id = @t",
            ("t", Guid.Parse(BootstrapSql.FakeTenantId))));
        Assert.Equal(0L, await CountAsync(
            "SELECT count(*) FROM identity.users WHERE id = @u", ("u", userId)));
    }
}
