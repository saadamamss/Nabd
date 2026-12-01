namespace Nabd.IsolationSuite;

using Nabd.Identity;
using Nabd.Identity.Contracts;
using Xunit;

// P5 spec 09b S6 — T6.4: the row the bootstrap created is a REAL account: it authenticates
// at the platform realm and changes its own password there. Own container, because the
// one-shot door only fires while no staff row exists.

public sealed class BootstrapLoginTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static string Uid() => Guid.NewGuid().ToString("N")[..12].ToLowerInvariant();

    private sealed class NullSender : IEmailSender
    {
        public Task SendAsync(EmailMessage message, CancellationToken ct = default) => Task.CompletedTask;
    }

    private UserAuthentication NewAuth() => new(pg.Db, new LoginThrottle(), new NullSender());

    [Fact]
    public async Task the_bootstrapped_admin_logs_in_and_changes_its_own_password()
    {
        var email = $"boot-{Uid()}@wall.test";
        var code = await BootstrapSql.CreateAsync(
            pg.Db, Guid.NewGuid(), email, "Boot Admin", "en",
            PasswordHasher.Hash("Bootstrap1!"));
        Assert.Null(code);

        var auth = NewAuth();

        var login = await auth.LoginAsync(new LoginRequest(email, "Bootstrap1!", Realm: "platform"));
        Assert.True(login.IsSuccess, login.Error);
        Assert.Equal(email, login.Value.User.Email);

        var change = await auth.ChangePasswordAsync(
            login.Value.User.UserId, new ChangePasswordRequest("Bootstrap1!", "Changed1!"));
        Assert.True(change.IsSuccess, change.Error);

        var relogin = await auth.LoginAsync(new LoginRequest(email, "Changed1!", Realm: "platform"));
        Assert.True(relogin.IsSuccess, relogin.Error);

        // and the old secret is dead — a changed password that still opens the door is not a change
        var stale = await auth.LoginAsync(new LoginRequest(email, "Bootstrap1!", Realm: "platform"));
        Assert.False(stale.IsSuccess);
    }
}
