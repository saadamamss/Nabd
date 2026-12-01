namespace Nabd.IsolationSuite;

using Npgsql;
using Xunit;

// P5 spec 09b S6 — T6.6: with a dependent row present, the script's guard fires FIRST and
// aborts the whole DO block. Nothing is deleted: the failure mode is a named decision, not a
// raw FK error after the user row is already gone. Own container (T6.5 purges the tenant).

public sealed class DemoTenantGuardTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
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
    public async Task a_dependent_row_makes_the_guard_fire_and_nothing_is_deleted()
    {
        var userId = Guid.NewGuid();
        await PurgeScript.SeedDemoTenantAsync(pg, userId, $"guard-{Uid()}@wall.test");

        // one dependent row in a table the guard knows: feedback.messages (NO ACTION FK)
        await using (var conn = await pg.Owner.OpenConnectionAsync())
        await using (var dependent = new NpgsqlCommand("""
            INSERT INTO feedback.messages (tenant_id, user_id, author_email, page, locale, message)
            VALUES (@t, @u, 'guard@wall.test', '/demo', 'en', 'a dependent row the guard must see')
            """, conn))
        {
            dependent.Parameters.AddWithValue("t", Guid.Parse(BootstrapSql.FakeTenantId));
            dependent.Parameters.AddWithValue("u", userId);
            await dependent.ExecuteNonQueryAsync();
        }

        var refusal = await Assert.ThrowsAsync<PostgresException>(() => PurgeScript.RunAsync(pg));

        Assert.Equal("P0001", refusal.SqlState);
        Assert.Contains("fake tenant still has", refusal.MessageText);
        Assert.Contains("feedback.messages", refusal.MessageText);

        // the exception aborted the block: both rows are still there
        Assert.Equal(1L, await CountAsync(
            "SELECT count(*) FROM identity.users WHERE tenant_id = @t",
            ("t", Guid.Parse(BootstrapSql.FakeTenantId))));
        Assert.Equal(1L, await CountAsync(
            "SELECT count(*) FROM identity.tenants WHERE id = @t",
            ("t", Guid.Parse(BootstrapSql.FakeTenantId))));
    }
}
