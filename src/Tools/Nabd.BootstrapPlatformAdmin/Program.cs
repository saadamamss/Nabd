// Nabd.BootstrapPlatformAdmin — P5 spec 09b S6 (owner ruling #5).
//
// Usage:  scripts/bootstrap-platform-admin.sh      (it reads the env and hides the password)
//
// The first staff row, exactly once, by the owner's hand. No public door, no secret in git:
// the password arrives through the environment, is hashed in this process, and never touches
// a file, an argv or a log. The database closes the door itself once any staff row exists.

using Nabd.BootstrapPlatformAdmin;
using Nabd.Identity;
using Npgsql;

return await Bootstrap.RunAsync(
    Environment.GetEnvironmentVariable,
    async (request, ct) =>
    {
        // Reached ONLY after every rule passed: IdentityDb's constructor throws when the
        // app credentials are absent, and that must not pre-empt a usage error (T6.3).
        var hash = PasswordHasher.Hash(request.Password);
        var db = new IdentityDb();
        await using var conn = await db.OpenPreAuthConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT identity.bootstrap_platform_admin(@u, @e, @n, @l, @h)
            """, conn);
        cmd.Parameters.AddWithValue("u", Guid.NewGuid());
        cmd.Parameters.AddWithValue("e", request.Email);
        cmd.Parameters.AddWithValue("n", request.Name);
        cmd.Parameters.AddWithValue("l", request.Locale);
        cmd.Parameters.AddWithValue("h", hash);

        var raw = await cmd.ExecuteScalarAsync(ct);
        return raw is null or DBNull ? null : (string)raw;
    },
    Console.Out,
    Console.Error);
