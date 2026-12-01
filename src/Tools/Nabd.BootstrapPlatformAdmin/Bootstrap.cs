namespace Nabd.BootstrapPlatformAdmin;

// P5 spec 09b S6 — the env contract and the rules, split from Program so a test can prove
// the refusals happen BEFORE any SQL: RunAsync validates first and only then calls `create`.

public sealed record BootstrapRequest(string Email, string Name, string Password, string Locale);

public static class Bootstrap
{
    public const int Usage = 2;    // missing/invalid input — nothing was attempted
    public const int Failed = 1;   // the database answered a code (e.g. identity:platform_exists)
    public const int Created = 0;

    public const string EmailVar = "NABD_BOOTSTRAP_EMAIL";
    public const string NameVar = "NABD_BOOTSTRAP_NAME";
    public const string PasswordVar = "NABD_BOOTSTRAP_PASSWORD";
    public const string LocaleVar = "NABD_BOOTSTRAP_LOCALE";

    /// <summary>
    /// The SAME rules TenantRegistration applies to a customer's first admin (invalid_email,
    /// weak_password, invalid_locale, invalid_name), so the first staff account cannot be
    /// weaker than a customer. The password is measured AS TYPED — never trimmed
    /// (MEMORY 80: a tidied password is a lockout).
    /// </summary>
    public static string? Check(string? email, string? name, string? password, string? locale)
    {
        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@'))
            return "identity:invalid_email";
        if (string.IsNullOrWhiteSpace(name))
            return "identity:invalid_name";
        if (string.IsNullOrWhiteSpace(password) || password.Length < 8)
            return "identity:weak_password";
        if (locale is not (null or "" or "ar" or "en"))
            return "identity:invalid_locale";
        return null;
    }

    public static async Task<int> RunAsync(
        Func<string, string?> read,
        Func<BootstrapRequest, CancellationToken, Task<string?>> create,
        TextWriter output,
        TextWriter error,
        CancellationToken ct = default)
    {
        foreach (var required in new[] { EmailVar, NameVar, PasswordVar })
        {
            if (string.IsNullOrWhiteSpace(read(required)))
            {
                error.WriteLine($"missing {required}");
                return Usage;
            }
        }

        var email = read(EmailVar)!.Trim();
        var name = read(NameVar)!.Trim();
        var password = read(PasswordVar)!;                       // as typed, no trim
        var locale = read(LocaleVar) is { Length: > 0 } l ? l : "en";

        var invalid = Check(email, name, password, locale);
        if (invalid is not null)
        {
            error.WriteLine(invalid);
            return Usage;
        }

        var code = await create(new BootstrapRequest(email, name, password, locale), ct);
        if (code is null)
        {
            output.WriteLine("created");
            return Created;
        }

        output.WriteLine(code);
        return Failed;
    }
}
