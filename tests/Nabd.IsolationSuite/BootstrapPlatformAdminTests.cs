namespace Nabd.IsolationSuite;

using Npgsql;
using Nabd.Identity;
using Nabd.Identity.Contracts;
using Xunit;

// P5 spec 09b S6 — the one-shot bootstrap.
//
// T6.1 and T6.2 live in SEPARATE classes on purpose: the door closes on the FIRST staff row,
// so "it creates one" and "it refuses the second" both depend on the whole staff table being
// empty at the start of a fact. A shared container would make either pass or fail by order
// (MEMORY 99).

public sealed class BootstrapCreatesTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static string Uid() => Guid.NewGuid().ToString("N")[..12].ToLowerInvariant();

    private async Task<long> CountAsync(string sql, params (string Name, object Value)[] args)
    {
        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    private async Task<object?> ScalarAsync(string sql, params (string Name, object Value)[] args)
    {
        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return await cmd.ExecuteScalarAsync();
    }

    // ---- T6.1: exactly one staff row, with a REAL argon2id hash ------------------------

    [Fact]
    public async Task bootstrap_creates_exactly_one_staff_row_with_a_real_hash()
    {
        var email = $"first-{Uid()}@wall.test";
        var id = Guid.NewGuid();

        var code = await BootstrapSql.CreateAsync(
            pg.Db, id, email, "First Admin", "ar", PasswordHasher.Hash("CorrectHorse1!"));

        Assert.Null(code);
        Assert.Equal(1L, await CountAsync("SELECT count(*) FROM identity.users WHERE tenant_id IS NULL"));
        Assert.Equal(1L, await CountAsync(
            "SELECT count(*) FROM identity.users WHERE id = @u AND tenant_id IS NULL", ("u", id)));

        var hash = (string?)await ScalarAsync(
            "SELECT password_hash FROM identity.users WHERE id = @u", ("u", id));
        Assert.NotNull(hash);
        Assert.StartsWith("argon2id$v=19$m=65536,t=3,p=1$", hash);

        Assert.Equal(email, (string?)await ScalarAsync(
            "SELECT email::text FROM identity.users WHERE id = @u", ("u", id)));
        Assert.Equal("ar", (string?)await ScalarAsync(
            "SELECT locale FROM identity.users WHERE id = @u", ("u", id)));
        Assert.Equal("First Admin", (string?)await ScalarAsync(
            "SELECT display_name FROM identity.users WHERE id = @u", ("u", id)));
    }
}

public sealed class BootstrapOnceTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static string Uid() => Guid.NewGuid().ToString("N")[..12].ToLowerInvariant();

    private async Task<long> CountAsync(string sql, params (string Name, object Value)[] args)
    {
        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    // ---- T6.2: the second call is refused and inserts NOTHING --------------------------

    [Fact]
    public async Task a_second_bootstrap_is_refused_and_inserts_nothing()
    {
        var first = await BootstrapSql.CreateAsync(
            pg.Db, Guid.NewGuid(), $"first-{Uid()}@wall.test", "First", "en",
            PasswordHasher.Hash("CorrectHorse1!"));
        Assert.Null(first);

        var secondId = Guid.NewGuid();
        var secondEmail = $"second-{Uid()}@wall.test";
        var second = await BootstrapSql.CreateAsync(
            pg.Db, secondId, secondEmail, "Second", "en", PasswordHasher.Hash("CorrectHorse1!"));

        Assert.Equal(IdentityErrors.PlatformExists, second);
        Assert.Equal(1L, await CountAsync("SELECT count(*) FROM identity.users WHERE tenant_id IS NULL"));
        Assert.Equal(0L, await CountAsync(
            "SELECT count(*) FROM identity.users WHERE id = @u", ("u", secondId)));
    }
}
