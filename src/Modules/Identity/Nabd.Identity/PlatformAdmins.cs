using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Nabd.Identity.Contracts;
using Nabd.SharedKernel;

namespace Nabd.Identity;

/// <summary>
/// P5 spec 09b S5 — the staff surface. Every write goes through a 0038 definer function
/// (the app lane cannot see a staff row at all), and every method writes ONE
/// <c>platform.audit</c> line, success or refusal.
/// S5a lands list + invite; S5b adds update + delete.
/// </summary>
public sealed class PlatformAdmins : IPlatformAdmins
{


    private readonly IdentityDb _db;
    private readonly IUserAuthentication _auth;
    private readonly ILogger<PlatformAdmins> _log;

    public PlatformAdmins(IdentityDb db, IUserAuthentication auth, ILogger<PlatformAdmins>? log = null)
    {
        _db = db;
        _auth = auth;
        _log = log ?? NullLogger<PlatformAdmins>.Instance;
    }

    public async Task<Result<IReadOnlyList<PlatformAdminRow>>> ListAsync(
        PlatformCaller acting, CancellationToken ct = default)
    {
        var deny = PermissionMatrix.AssertPlatform(acting, Operations.PlatformAdminList);
        if (deny is not null)
        {
            PlatformAudit.Write(_log, acting, Operations.PlatformAdminList, null, null, "denied");
            return Result<IReadOnlyList<PlatformAdminRow>>.Failure(deny);
        }

        var rows = new List<PlatformAdminRow>();
        await using var conn = await _db.OpenPlatformConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT user_id, email, display_name, locale, created_at, activated
              FROM identity.platform_list_users(@actor, 'platform', 200, 0)
             WHERE user_id IS NOT NULL
             ORDER BY created_at, user_id
            """, conn);
        cmd.Parameters.AddWithValue("actor", acting.UserId);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) rows.Add(new PlatformAdminRow(
            reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
            reader.GetString(3), reader.GetDateTime(4), reader.GetBoolean(5)));

        PlatformAudit.Write(_log, acting, Operations.PlatformAdminList, null, null, "listed");
        return Result<IReadOnlyList<PlatformAdminRow>>.Success(rows);
    }

    public async Task<Result<PlatformAdminRow>> InviteAsync(
        PlatformCaller acting, PlatformNewAdminRequest request, CancellationToken ct = default)
    {
        var deny = PermissionMatrix.AssertPlatform(acting, Operations.PlatformAdminCreate);
        if (deny is not null)
        {
            PlatformAudit.Write(_log, acting, Operations.PlatformAdminCreate, null, null, "denied");
            return Result<PlatformAdminRow>.Failure(deny);
        }

        if (string.IsNullOrWhiteSpace(request.Email) || !request.Email.Contains('@'))
        {
            PlatformAudit.Write(_log, acting, Operations.PlatformAdminCreate, null, null, "denied");
            return Result<PlatformAdminRow>.Failure("identity:invalid_email");
        }
        if (request.Locale is not ("ar" or "en"))
        {
            PlatformAudit.Write(_log, acting, Operations.PlatformAdminCreate, null, null, "denied");
            return Result<PlatformAdminRow>.Failure(IdentityErrors.InvalidLocale);
        }

        var userId = Guid.NewGuid();
        await using var conn = await _db.OpenPlatformConnectionAsync(ct);

        string? code;
        try
        {
            // password_hash NULL on purpose: an invited account has NO usable secret until
            // the reset email below is used, so a password never travels to a second person.
            await using var cmd = new NpgsqlCommand("""
                SELECT identity.platform_create_admin(@actor, @user, @email, @name, @locale, NULL::text)
                """, conn);
            cmd.Parameters.AddWithValue("actor", acting.UserId);
            cmd.Parameters.AddWithValue("user", userId);
            cmd.Parameters.AddWithValue("email", request.Email);
            cmd.Parameters.AddWithValue("name", request.DisplayName);
            cmd.Parameters.AddWithValue("locale", request.Locale);
            // NULL means success; DBNull is how that arrives, and a direct cast throws.
            var raw = await cmd.ExecuteScalarAsync(ct);
            code = raw is null or DBNull ? null : (string)raw;
        }
        catch (PostgresException ex) when (ex.SqlState == "23505")
        {
            // The function checks the same condition; this catches the race, not the rule.
            code = IdentityErrors.EmailTaken;
        }

        if (code is not null)
        {
            PlatformAudit.Write(_log, acting, Operations.PlatformAdminCreate, null, userId, "denied");
            return Result<PlatformAdminRow>.Failure(code);
        }

        // The row exists and is committed at this point. The reset send is the shared lane —
        // realm-blind, and email is globally unique, so it can only touch this staff row. If it
        // fails the row STAYS and the outcome says so: an invite that half-succeeded is
        // visible, and the console can resend. One audit line, as the spec requires.
        var outcome = "created+invite_failed";
        try
        {
            var sent = await _auth.RequestPasswordResetAsync(
                new ResetPasswordRequest(request.Email), ct);
            if (sent.IsSuccess) outcome = "created+invited";
        }
        catch (Exception)
        {
            // Deliberately not rethrown: the account exists, and the audit line records the
            // half-state. Swallowing it silently would be wrong — the outcome names it.
        }

        var createdAt = (await ReadRowAsync(conn, acting.UserId, userId, ct))?.CreatedAt
            ?? DateTimeOffset.UtcNow;
        PlatformAudit.Write(_log, acting, Operations.PlatformAdminCreate, null, userId, outcome);

        return Result<PlatformAdminRow>.Success(new PlatformAdminRow(
            userId, request.Email, request.DisplayName, request.Locale, createdAt,
            Activated: false)); // NULL password_hash by construction
    }

    public async Task<Result<PlatformAdminRow>> UpdateAsync(
        PlatformCaller acting, Guid userId, string displayName, string locale, CancellationToken ct = default)
    {
        var deny = PermissionMatrix.AssertPlatform(acting, Operations.PlatformAdminUpdate);
        if (deny is not null)
        {
            PlatformAudit.Write(_log, acting, Operations.PlatformAdminUpdate, null, userId, "denied");
            return Result<PlatformAdminRow>.Failure(deny);
        }
        if (locale is not ("ar" or "en"))
        {
            PlatformAudit.Write(_log, acting, Operations.PlatformAdminUpdate, null, userId, "denied");
            return Result<PlatformAdminRow>.Failure(IdentityErrors.InvalidLocale);
        }

        await using var conn = await _db.OpenPlatformConnectionAsync(ct);
        var code = await CallAsync(conn, "SELECT identity.platform_update_admin(@actor, @user, @name, @locale)",
            ("actor", acting.UserId), ("user", userId), ("name", displayName), ("locale", locale), ct);

        if (code is not null)
        {
            PlatformAudit.Write(_log, acting, Operations.PlatformAdminUpdate, null, userId, "denied");
            return Result<PlatformAdminRow>.Failure(code);
        }

        var row = await ReadRowAsync(conn, acting.UserId, userId, ct);
        if (row is null)
            // The write succeeded, so the row exists — it fell outside the list's 200-row cap.
            // Lying with a fabricated response would be worse than failing loudly here.
            throw new InvalidOperationException(
                "platform_update_admin succeeded but the staff row is outside the list's 200-row window");

        PlatformAudit.Write(_log, acting, Operations.PlatformAdminUpdate, null, userId, "updated");
        return Result<PlatformAdminRow>.Success(row);
    }

    public async Task<Result<Unit>> DeleteAsync(
        PlatformCaller acting, Guid userId, CancellationToken ct = default)
    {
        var deny = PermissionMatrix.AssertPlatform(acting, Operations.PlatformAdminDelete);
        if (deny is not null)
        {
            PlatformAudit.Write(_log, acting, Operations.PlatformAdminDelete, null, userId, "denied");
            return Result<Unit>.Failure(deny);
        }

        await using var conn = await _db.OpenPlatformConnectionAsync(ct);
        var code = await CallAsync(conn, "SELECT identity.platform_delete_admin(@actor, @user)",
            ("actor", acting.UserId), ("user", userId), ct);

        if (code is not null)
        {
            PlatformAudit.Write(_log, acting, Operations.PlatformAdminDelete, null, userId, "denied");
            return Result<Unit>.Failure(code);
        }

        PlatformAudit.Write(_log, acting, Operations.PlatformAdminDelete, null, userId, "deleted");
        return Result<Unit>.Success(Unit.Value);
    }

    /// <summary>
    /// One of 0038's doors: NULL means success, DBNull is how that arrives, and a direct
    /// cast to string throws on it (measured — the first T5.2 run died exactly here).
    /// </summary>
    private static async Task<string?> CallAsync(
        NpgsqlConnection conn, string sql, (string Name, object Value) one,
        (string Name, object Value) two, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue(one.Name, one.Value);
        cmd.Parameters.AddWithValue(two.Name, two.Value);
        var raw = await cmd.ExecuteScalarAsync(ct);
        return raw is null or DBNull ? null : (string)raw;
    }

    private static async Task<string?> CallAsync(
        NpgsqlConnection conn, string sql, (string Name, object Value) one,
        (string Name, object Value) two, (string Name, object Value) three,
        (string Name, object Value) four, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue(one.Name, one.Value);
        cmd.Parameters.AddWithValue(two.Name, two.Value);
        cmd.Parameters.AddWithValue(three.Name, three.Value);
        cmd.Parameters.AddWithValue(four.Name, four.Value);
        var raw = await cmd.ExecuteScalarAsync(ct);
        return raw is null or DBNull ? null : (string)raw;
    }

    /// <summary>
    /// A staff row as the app sees it: through S4's definer list (the app lane cannot select
    /// a staff row at all). Null only when the row is outside the list's 200-row window.
    /// </summary>
    private static async Task<PlatformAdminRow?> ReadRowAsync(
        NpgsqlConnection conn, Guid actor, Guid userId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT user_id, email, display_name, locale, created_at, activated
              FROM identity.platform_list_users(@actor, 'platform', 200, 0)
             WHERE user_id = @user
            """, conn);
        cmd.Parameters.AddWithValue("actor", actor);
        cmd.Parameters.AddWithValue("user", userId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new PlatformAdminRow(
            reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
            reader.GetString(3), reader.GetDateTime(4), reader.GetBoolean(5));
    }
}
