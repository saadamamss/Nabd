using System.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Nabd.Identity.Contracts;
using Nabd.SharedKernel;

namespace Nabd.Identity;

/// <summary>
/// FR-04: user management inside the caller's tenant — add / set role / set locale / delete.
/// Two-layer enforcement, layer 2 lives HERE: permission asserts from the caller context
/// (07 §5) happen BEFORE any data access; the API layer's attributes are layer 1 (spec 04 makes
/// them real — this service must be safe even if layer 1 goes missing, the removal-drill promise).
/// Caller context comes from verified JWT (never client-invented); tenant comes from the token.
/// </summary>
// P5 spec 09b S4: one singleton, two contracts — the platform door calls the SAME cores
// the tenant door calls, so "create a user" cannot mean two things in one house.
public sealed class UserManagement : IUserManagement, IPlatformUsers
{
    private static readonly string[] Locales = ["ar", "en"];  // FR-06's stored preference (UI at P5)
    private static readonly string[] RoleCodes = ["viewer", "tenant_admin", "platform_admin"]; // FR-03: 3 exactly

    private readonly IdentityDb _db;
    private readonly ILogger<UserManagement> _log;

    // The logger is optional so the suite's one-argument construction sites stay true;
    // Program.cs injects the real one, and NullLogger only ever sees a test.
    public UserManagement(IdentityDb db, ILogger<UserManagement>? log = null)
    {
        _db = db;
        _log = log ?? NullLogger<UserManagement>.Instance;
    }

    public async Task<Result<UserSnapshot>> CreateUserAsync(
        CallerContext acting, NewUserRequest request, CancellationToken ct = default)
    {
        // ---- layer 2 asserts (07 §5): management is tenant_admin work, OWN tenant only ----
        var forbidden = PermissionMatrix.Assert(acting, Operations.UserCreate, request.TargetTenantId);
        if (forbidden is not null) return Result<UserSnapshot>.Failure(forbidden);

        return await CreateUserCoreAsync(request.TargetTenantId, request, ct);
    }

    // ---- the PLATFORM door (spec 09b S4a): audited lane, no tenant comparison ----------

    public async Task<Result<PlatformUserPage>> ListUsersAsync(
        PlatformCaller acting, string realm, int limit, int offset, CancellationToken ct = default)
    {
        var deny = PermissionMatrix.AssertPlatform(acting, Operations.UserListAll);
        if (deny is not null)
        {
            PlatformAudit.Write(_log, acting, Operations.UserListAll, null, null, "denied");
            return Result<PlatformUserPage>.Failure(deny);
        }

        var rows = new List<PlatformUserRow>();
        long total = 0;

        // The definer function re-derives the actor's authority itself (I5): no RLS wall
        // is disarmed, and a wrong p_actor returns 0 rows rather than the fleet.
        await using var conn = await _db.OpenPlatformConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            SELECT user_id, tenant_id, tenant_name, email, display_name, locale,
                   role_code, created_at, total
              FROM identity.platform_list_users(@actor, @realm, @limit, @offset)
            """, conn);
        cmd.Parameters.AddWithValue("actor", acting.UserId);
        cmd.Parameters.AddWithValue("realm", realm);
        cmd.Parameters.AddWithValue("limit", limit);          // clamped in SQL, not here
        cmd.Parameters.AddWithValue("offset", offset);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            total = reader.GetInt64(8);                 // every row carries the true total
            if (reader.IsDBNull(0)) continue;           // the empty page's sentinel row (T4.10)

            rows.Add(new PlatformUserRow(
                reader.GetGuid(0),
                reader.IsDBNull(1) ? null : reader.GetGuid(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.GetDateTime(7)));
        }

        PlatformAudit.Write(_log, acting, Operations.UserListAll, null, null, "listed");

        return Result<PlatformUserPage>.Success(new PlatformUserPage(rows, total));
    }

    public async Task<Result<UserSnapshot>> CreateUserAsync(
        PlatformCaller acting, PlatformNewUserRequest request, CancellationToken ct = default)
    {
        var deny = PermissionMatrix.AssertPlatform(acting, Operations.UserCreateAll);
        if (deny is not null)
        {
            PlatformAudit.Write(_log, acting, Operations.UserCreateAll, request.TenantId, null, "denied");
            return Result<UserSnapshot>.Failure(deny);
        }

        var result = await CreateUserCoreAsync(request.TenantId, new NewUserRequest(
            TargetTenantId: request.TenantId,
            Email: request.Email,
            DisplayName: request.DisplayName,
            Locale: request.Locale,
            Password: request.Password,
            RoleCode: request.RoleCode), ct);

        // ONE line per crossing, success or refusal — and never `created` for a refusal.
        // The audit is written AFTER the core so a rejected role/email is recorded as what
        // it was (`denied`), not as a creation that did not happen.
        PlatformAudit.Write(_log, acting, Operations.UserCreateAll, request.TenantId, result.IsSuccess ? result.Value.UserId : null,
            result.IsSuccess ? "created" : "denied");

        return result;
    }

    public async Task<Result<UserSnapshot>> SetRoleAsync(
        PlatformCaller acting, Guid tenantId, Guid userId, string roleCode, CancellationToken ct = default)
    {
        var deny = PermissionMatrix.AssertPlatform(acting, Operations.UserRoleSetAll);
        if (deny is not null)
        {
            PlatformAudit.Write(_log, acting, Operations.UserRoleSetAll, tenantId, userId, "denied");
            return Result<UserSnapshot>.Failure(deny);
        }

        var result = await SetUserRoleCoreAsync(tenantId, userId, roleCode, ct);
        PlatformAudit.Write(_log, acting, Operations.UserRoleSetAll, tenantId, userId,
            result.IsSuccess ? "role_set" : "denied");
        return result;
    }

    public async Task<Result<UserSnapshot>> SetLocaleAsync(
        PlatformCaller acting, Guid tenantId, Guid userId, string locale, CancellationToken ct = default)
    {
        var deny = PermissionMatrix.AssertPlatform(acting, Operations.UserLocaleSetAll);
        if (deny is not null)
        {
            PlatformAudit.Write(_log, acting, Operations.UserLocaleSetAll, tenantId, userId, "denied");
            return Result<UserSnapshot>.Failure(deny);
        }

        var result = await SetUserLocaleCoreAsync(tenantId, userId, locale, ct);
        PlatformAudit.Write(_log, acting, Operations.UserLocaleSetAll, tenantId, userId,
            result.IsSuccess ? "locale_set" : "denied");
        return result;
    }

    // A platform delete is NOT a self-delete: the caller is staff (no tenant), the target is
    // a customer. That is why the self-refusal lives in the tenant door above, not the core.
    public async Task<Result<Unit>> DeleteUserAsync(
        PlatformCaller acting, Guid tenantId, Guid userId, CancellationToken ct = default)
    {
        var deny = PermissionMatrix.AssertPlatform(acting, Operations.UserDeleteAll);
        if (deny is not null)
        {
            PlatformAudit.Write(_log, acting, Operations.UserDeleteAll, tenantId, userId, "denied");
            return Result<Unit>.Failure(deny);
        }

        var result = await DeleteUserCoreAsync(tenantId, userId, ct);
        PlatformAudit.Write(_log, acting, Operations.UserDeleteAll, tenantId, userId,
            result.IsSuccess ? "deleted" : "denied");
        return result;
    }

    /// <summary>
    /// The create body BOTH doors run after their own assert. The role whitelist, the
    /// locale whitelist and the email/password checks live here once, so the platform
    /// door cannot create what the tenant door cannot (T4.4's first wall).
    /// </summary>
    private async Task<Result<UserSnapshot>> CreateUserCoreAsync(
        Guid tenantId, NewUserRequest request, CancellationToken ct)
    {
        if (request.RoleCode is not ("viewer" or "tenant_admin"))
            return Result<UserSnapshot>.Failure(IdentityErrors.RoleUnknown); // only platform_admin exists as a code, but no caller may ASSIGN it here
        if (request.Locale is not ("ar" or "en"))
            return Result<UserSnapshot>.Failure(IdentityErrors.InvalidLocale);
        if (string.IsNullOrWhiteSpace(request.Email) || !request.Email.Contains('@'))
            return Result<UserSnapshot>.Failure("identity:invalid_email");
        if (string.IsNullOrWhiteSpace(request.Password) || request.Password.Length < 8)
            return Result<UserSnapshot>.Failure("identity:weak_password");

        var userId = Guid.NewGuid();
        var passwordHash = PasswordHasher.Hash(request.Password);
        var (conn, tx) = await _db.OpenTenantScopeAsync(tenantId, ct);
        try
        {
            // The check is REALM-SCOPED (P5 spec 09b S4b, T4.8): a staff row may hold the same
            // address as a customer, so only CUSTOMER rows can make this address taken. It
            // matches uq_users_email_tenant (`WHERE tenant_id IS NOT NULL`); RLS already hides
            // the other realm on this connection — the predicate keeps the intent explicit if
            // the policy or the connection ever changes.
            if (await ExistsAsync(conn, tx,
                "SELECT EXISTS(SELECT 1 FROM identity.users WHERE email = @v AND tenant_id IS NOT NULL);",
                request.Email, ct))
                return Result<UserSnapshot>.Failure(IdentityErrors.EmailTaken);

            await using var cmd = new NpgsqlCommand("""
                INSERT INTO identity.users (id, tenant_id, email, display_name, locale, password_hash)
                VALUES (@id, @tenant, @email, @name, @locale, @hash)
                """, conn, tx);
            cmd.Parameters.AddWithValue("id", userId);
            cmd.Parameters.AddWithValue("tenant", tenantId);
            cmd.Parameters.AddWithValue("email", request.Email);
            cmd.Parameters.AddWithValue("name", request.DisplayName);
            cmd.Parameters.AddWithValue("locale", request.Locale);
            cmd.Parameters.AddWithValue("hash", passwordHash);
            await cmd.ExecuteNonQueryAsync(ct);

            await using var roleCmd = new NpgsqlCommand("""
                INSERT INTO identity.user_roles (user_id, role_code, tenant_id)
                VALUES (@user, @role, @tenant)
                """, conn, tx);
            roleCmd.Parameters.AddWithValue("user", userId);
            roleCmd.Parameters.AddWithValue("role", request.RoleCode);
            roleCmd.Parameters.AddWithValue("tenant", tenantId);
            await roleCmd.ExecuteNonQueryAsync(ct);

            await tx.CommitAsync(ct);
            return Result<UserSnapshot>.Success(
                new UserSnapshot(userId, tenantId, request.Email, request.RoleCode, request.Locale,
                    request.DisplayName));
        }
        catch (PostgresException ex) when (ex.SqlState == "23505")
        {
            await tx.RollbackAsync(ct);
            return Result<UserSnapshot>.Failure(IdentityErrors.EmailTaken);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
        finally
        {
            await conn.DisposeAsync();
        }
    }

    public async Task<Result<IReadOnlyList<UserSnapshot>>> ListUsersAsync(CallerContext acting, Guid tenantId, CancellationToken ct = default)
    {
        var forbidden = PermissionMatrix.Assert(acting, Operations.UserRead, tenantId);
        if (forbidden is not null) return Result<IReadOnlyList<UserSnapshot>>.Failure(forbidden);
        
        var (conn, tx) = await _db.OpenTenantScopeAsync(tenantId, ct);

        try
        {

            var list = new List<UserSnapshot>();

            await using (var cmd = new NpgsqlCommand("""
                SELECT u.id, u.tenant_id, u.email::text,u.display_name, u.locale, COALESCE(r.role_code, 'viewer')
                FROM identity.users u
                LEFT JOIN identity.user_roles r ON r.user_id = u.id AND r.tenant_id = u.tenant_id
                WHERE u.tenant_id = @t
                ORDER BY u.email
                """, conn, tx))
            {

                cmd.Parameters.AddWithValue("t", tenantId);

                await using var reader = await cmd.ExecuteReaderAsync(ct);

                while (await reader.ReadAsync(ct)) list.Add(new UserSnapshot(
                    reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(5),
                    reader.GetString(4), reader.GetString(3)));
            }

            await tx.CommitAsync(ct);

            return Result<IReadOnlyList<UserSnapshot>>.Success(list);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
        finally
        {
            await conn.DisposeAsync();
        }
    }

    public async Task<Result<UserSnapshot>> SetUserRoleAsync(
        CallerContext acting, UserRoleChangeRequest request, CancellationToken ct = default)
    {
        var forbidden = PermissionMatrix.Assert(acting, Operations.UserRoleSet, request.TargetTenantId);
        if (forbidden is not null) return Result<UserSnapshot>.Failure(forbidden);

        return await SetUserRoleCoreAsync(request.TargetTenantId, request.TargetUserId, request.RoleCode, ct);
    }

    /// <summary>
    /// The role body BOTH doors run (P5 spec 09b S4b): the whitelist and the last-admin
    /// guard have ONE definition, so the platform lane cannot empty a tenant either.
    /// </summary>
    private async Task<Result<UserSnapshot>> SetUserRoleCoreAsync(
        Guid tenantId, Guid userId, string roleCode, CancellationToken ct)
    {
        var request = new UserRoleChangeRequest(tenantId, userId, roleCode);

        if (request.RoleCode is not ("viewer" or "tenant_admin"))
            return Result<UserSnapshot>.Failure(IdentityErrors.RoleUnknown);

        var (conn, tx) = await _db.OpenTenantScopeAsync(request.TargetTenantId, ct);
        try
        {
            var user = await FindUserRowAsync(conn, tx, request.TargetUserId, ct);
            if (user is null)
                return Result<UserSnapshot>.Failure(IdentityErrors.UserNotFound);

            // the LAST-admin guard: tenant_admin must always remain reachable for someone
            if (user.Value.currentRole == "tenant_admin" && request.RoleCode != "tenant_admin")
            {
                var adminCount = await CountTenantAdminsAsync(conn, tx, request.TargetTenantId, ct);
                if (adminCount <= 1)
                    return Result<UserSnapshot>.Failure(IdentityErrors.LastAdmin);
            }

            await using (var del = new NpgsqlCommand("""
                DELETE FROM identity.user_roles WHERE user_id = @u AND tenant_id = @t;
                """, conn, tx))
            {
                del.Parameters.AddWithValue("u", request.TargetUserId);
                del.Parameters.AddWithValue("t", request.TargetTenantId);
                await del.ExecuteNonQueryAsync(ct);
            }

            await using (var ins = new NpgsqlCommand("""
                INSERT INTO identity.user_roles (user_id, role_code, tenant_id)
                VALUES (@u, @r, @t);
                """, conn, tx))
            {
                ins.Parameters.AddWithValue("u", request.TargetUserId);
                ins.Parameters.AddWithValue("r", request.RoleCode);
                ins.Parameters.AddWithValue("t", request.TargetTenantId);
                await ins.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
            return Result<UserSnapshot>.Success(
                user.Value.snapshot with { Role = request.RoleCode });
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
        finally
        {
            await conn.DisposeAsync();
        }
    }

    public async Task<Result<UserSnapshot>> SetUserLocaleAsync(
        CallerContext acting, UserLocaleUpdateRequest request, CancellationToken ct = default)
    {
        // P5 spec 09b S3: this door is OTHERS-only. Self-service has exactly one home
        // (/api/v1/auth/locale), so there is one door per intent instead of two with
        // different rules; AssertSelf is gone with its last caller.
        var forbidden = PermissionMatrix.Assert(acting, Operations.UserLocaleSetOthers,
            request.TargetTenantId);
        if (forbidden is not null) return Result<UserSnapshot>.Failure(forbidden);

        return await SetUserLocaleCoreAsync(request.TargetTenantId, request.TargetUserId, request.Locale, ct);
    }

    /// <summary>The locale body BOTH doors run — the `ar|en` whitelist has one home.</summary>
    private async Task<Result<UserSnapshot>> SetUserLocaleCoreAsync(
        Guid tenantId, Guid userId, string locale, CancellationToken ct)
    {
        var request = new UserLocaleUpdateRequest(tenantId, userId, locale);

        if (request.Locale is not ("ar" or "en"))
            return Result<UserSnapshot>.Failure(IdentityErrors.InvalidLocale);

        var (conn, tx) = await _db.OpenTenantScopeAsync(request.TargetTenantId, ct);
        try
        {
            var user = await FindUserRowAsync(conn, tx, request.TargetUserId, ct);
            if (user is null)
                return Result<UserSnapshot>.Failure(IdentityErrors.UserNotFound);

            await using var cmd = new NpgsqlCommand(
                "UPDATE identity.users SET locale = @l WHERE id = @u;", conn, tx);
            cmd.Parameters.AddWithValue("l", request.Locale);
            cmd.Parameters.AddWithValue("u", request.TargetUserId);
            await cmd.ExecuteNonQueryAsync(ct);

            await tx.CommitAsync(ct);
            return Result<UserSnapshot>.Success(user.Value.snapshot with { Locale = request.Locale });
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
        finally
        {
            await conn.DisposeAsync();
        }
    }

    public async Task<Result<Unit>> DeleteUserAsync(
        CallerContext acting, Guid targetTenantId, Guid targetUserId, CancellationToken ct = default)
    {
        var forbidden = PermissionMatrix.Assert(acting, Operations.UserDelete, targetTenantId);
        if (forbidden is not null) return Result<Unit>.Failure(forbidden);

        if (targetUserId == acting.UserId)
            return Result<Unit>.Failure(IdentityErrors.SelfDelete); // no admin removes themselves into a locked office

        return await DeleteUserCoreAsync(targetTenantId, targetUserId, ct);
    }

    /// <summary>
    /// The delete body BOTH doors run. The self-refusal is NOT here (S4b): from the platform
    /// lane a staff caller deleting a customer is never a self-delete. The last-admin guard
    /// stays here, so neither door can empty a tenant.
    /// </summary>
    private async Task<Result<Unit>> DeleteUserCoreAsync(
        Guid targetTenantId, Guid targetUserId, CancellationToken ct)
    {
        var (conn, tx) = await _db.OpenTenantScopeAsync(targetTenantId, ct);
        try
        {
            var user = await FindUserRowAsync(conn, tx, targetUserId, ct);
            if (user is null)
                return Result<Unit>.Failure(IdentityErrors.UserNotFound);

            if (user.Value.currentRole == "tenant_admin")
            {
                var adminCount = await CountTenantAdminsAsync(conn, tx, targetTenantId, ct);
                if (adminCount <= 1)
                    return Result<Unit>.Failure(IdentityErrors.LastAdmin);
            }

            // FKs CASCADE for user_roles + refresh_tokens (0004), so the row delete is complete
            await using var cmd = new NpgsqlCommand(
                "DELETE FROM identity.users WHERE id = @u;", conn, tx);
            cmd.Parameters.AddWithValue("u", targetUserId);
            await cmd.ExecuteNonQueryAsync(ct);

            await tx.CommitAsync(ct);
            return Result<Unit>.Success(Unit.Value);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
        finally
        {
            await conn.DisposeAsync();
        }
    }

    // ---- helpers ----

    private static async Task<bool> ExistsAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, string sql, string value, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        cmd.Parameters.AddWithValue("v", value);
        return await cmd.ExecuteScalarAsync(ct) is bool b && b;
    }

    private static async Task<(UserSnapshot snapshot, string currentRole)?> FindUserRowAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid userId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT u.id, u.tenant_id, u.email::text AS email, u.display_name, u.locale,
                   COALESCE(r.role_code, 'viewer') AS role_code
            FROM identity.users u
            LEFT JOIN identity.user_roles r ON r.user_id = u.id AND r.tenant_id = u.tenant_id
            WHERE u.id = @u
            """, conn, tx);
        cmd.Parameters.AddWithValue("u", userId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        var snap = new UserSnapshot(
            reader.GetGuid(0), reader.GetGuid(1),
            reader.GetString(2), reader.GetString(5), reader.GetString(4), reader.GetString(3));
        return (snap, reader.GetString(5));
    }

    private static async Task<int> CountTenantAdminsAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, Guid tenantId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT count(*) FROM identity.user_roles
            WHERE tenant_id = @t AND role_code = 'tenant_admin';
            """, conn, tx);
        cmd.Parameters.AddWithValue("t", tenantId);
        var raw = await cmd.ExecuteScalarAsync(ct);
        return raw is long n ? (int)n : 0;
    }
}
