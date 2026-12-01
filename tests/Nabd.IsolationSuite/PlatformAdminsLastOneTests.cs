namespace Nabd.IsolationSuite;

using Nabd.Identity;
using Nabd.Identity.Contracts;
using Npgsql;
using Xunit;

// P5 spec 09b S5b — T5.5, in its OWN container on purpose: the last-admin rule counts
// EVERY staff row in the database, so the fact can only be true where the staff table
// holds this class's rows and nothing else. Sharing PlatformAdminsTests' container would
// make it order-dependent (each fact there seeds staff), which is exactly the coupling
// the rule is meant to prevent.

public sealed class PlatformAdminsLastOneTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static string Uid() => Guid.NewGuid().ToString("N")[..12].ToLowerInvariant();

    private sealed class NullSender : IEmailSender
    {
        public Task SendAsync(EmailMessage message, CancellationToken ct = default) => Task.CompletedTask;
    }

    private PlatformAdmins NewService() =>
        new(pg.Db, new UserAuthentication(pg.Db, new LoginThrottle(), new NullSender()));

    private async Task<long> OwnerCountAsync(string sql, params (string Name, object Value)[] args)
    {
        await using var conn = await pg.Owner.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    // ---- T5.5: the last admin is refused; one of two goes and takes its tokens ---------

    [Fact]
    public async Task the_last_admin_cannot_be_deleted_and_one_of_two_can()
    {
        var onlyId = await pg.CreatePlatformAdminAsync($"only-{Uid()}@wall.test", password: null);
        var actor = new PlatformCaller(onlyId, ["platform_admin"]);
        var svc = NewService();

        // deleting the last admin — even yourself — is refused by the DATABASE rule
        var refused = await svc.DeleteAsync(actor, onlyId);
        Assert.False(refused.IsSuccess);
        Assert.Equal(IdentityErrors.LastAdmin, refused.Error);
        Assert.Equal(1L, await OwnerCountAsync(
            "SELECT count(*) FROM identity.users WHERE tenant_id IS NULL"));

        // a second admin makes the same delete legal
        var otherId = await pg.CreatePlatformAdminAsync($"other-{Uid()}@wall.test", "CorrectHorse1!");
        await using (var conn = await pg.Owner.OpenConnectionAsync())
        await using (var session = new NpgsqlCommand("""
            INSERT INTO identity.refresh_tokens (user_id, token_hash, expires_at)
            VALUES (@u, @h, now() + interval '7 days')
            """, conn))
        {
            session.Parameters.AddWithValue("u", otherId);
            session.Parameters.AddWithValue("h", $"t5-5-{Uid()}");
            await session.ExecuteNonQueryAsync();
        }

        var deleted = await svc.DeleteAsync(actor, otherId);
        Assert.True(deleted.IsSuccess, deleted.Error);
        Assert.Equal(0L, await OwnerCountAsync(
            "SELECT count(*) FROM identity.users WHERE id = @u", ("u", otherId)));
        Assert.Equal(0L, await OwnerCountAsync(
            "SELECT count(*) FROM identity.refresh_tokens WHERE user_id = @u", ("u", otherId)));
        Assert.Equal(1L, await OwnerCountAsync(
            "SELECT count(*) FROM identity.users WHERE id = @u", ("u", onlyId)));
    }
}
