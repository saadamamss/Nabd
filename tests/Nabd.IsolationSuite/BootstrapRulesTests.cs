namespace Nabd.IsolationSuite;

using Nabd.BootstrapPlatformAdmin;
using Xunit;

// P5 spec 09b S6 — T6.3: the tool refuses a bad email / short password / unknown locale
// BEFORE it touches the database. No fixture: these facts must pass with no database at all,
// which is itself the proof that validation precedes any connection.

public sealed class BootstrapRulesTests
{
    [Theory]
    [InlineData("not-an-email", "Name", "CorrectHorse1!", "en", "identity:invalid_email")]
    [InlineData("a@b.test", "Name", "short", "en", "identity:weak_password")]
    [InlineData("a@b.test", "Name", "CorrectHorse1!", "fr", "identity:invalid_locale")]
    [InlineData("a@b.test", "  ", "CorrectHorse1!", "en", "identity:invalid_name")]
    public void the_rules_match_registrations(
        string email, string name, string password, string locale, string expected) =>
        Assert.Equal(expected, Bootstrap.Check(email, name, password, locale));

    [Fact]
    public void a_valid_invocation_passes()
    {
        Assert.Null(Bootstrap.Check("first@x.test", "First Admin", "CorrectHorse1!", "ar"));
        Assert.Null(Bootstrap.Check("first@x.test", "First Admin", "CorrectHorse1!", null));   // en default
    }

    [Fact]
    public async Task an_invalid_invocation_never_reaches_the_database()
    {
        var calls = 0;
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exit = await Bootstrap.RunAsync(
            variable => variable switch
            {
                Bootstrap.EmailVar => "a@b.test",
                Bootstrap.NameVar => "First Admin",
                Bootstrap.PasswordVar => "short",       // the refusal under test
                _ => null,
            },
            (_, _) => { calls++; return Task.FromResult<string?>(null); },
            output,
            error);

        Assert.Equal(Bootstrap.Usage, exit);
        Assert.Equal(0, calls);
        Assert.Contains("identity:weak_password", error.ToString());
        Assert.Empty(output.ToString());
    }

    [Fact]
    public async Task a_missing_variable_is_named_and_nothing_is_attempted()
    {
        var calls = 0;
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exit = await Bootstrap.RunAsync(
            variable => variable == Bootstrap.PasswordVar ? null : "x",
            (_, _) => { calls++; return Task.FromResult<string?>(null); },
            output,
            error);

        Assert.Equal(Bootstrap.Usage, exit);
        Assert.Equal(0, calls);
        Assert.Contains(Bootstrap.PasswordVar, error.ToString());
    }

    [Fact]
    public async Task a_database_code_is_printed_and_exits_one()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exit = await Bootstrap.RunAsync(
            variable => variable switch
            {
                Bootstrap.EmailVar => "a@b.test",
                Bootstrap.NameVar => "First Admin",
                Bootstrap.PasswordVar => "CorrectHorse1!",
                _ => null,
            },
            (_, _) => Task.FromResult<string?>("identity:platform_exists"),
            output,
            error);

        Assert.Equal(Bootstrap.Failed, exit);
        Assert.Contains("identity:platform_exists", output.ToString());
    }
}
