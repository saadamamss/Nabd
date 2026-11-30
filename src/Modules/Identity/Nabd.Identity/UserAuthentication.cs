using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.IdentityModel.Tokens;
using Nabd.Identity.Contracts;
using Nabd.SharedKernel;
using Npgsql;

namespace Nabd.Identity;

public sealed class UserAuthentication : IUserAuthentication
{
    private readonly IdentityDb _db;
    private readonly LoginThrottle _throttle;
    private readonly IEmailSender _sender;
    
    public UserAuthentication(IdentityDb db, LoginThrottle throttle, IEmailSender sender)
    {
        _db = db;
        _throttle = throttle;
        _sender = sender;
    }

    public async Task<Result<LoginResult>> LoginAsync(LoginRequest request, CancellationToken ct = default)
    {
        // The realm is the ROUTE's, never the body's (spec 09b): the customer controller
        // hard-codes "tenant", the platform controller "platform". Anything else is the same
        // generic denial, so neither door can be used to probe the other realm's accounts.
        var realm = request.Realm;
        if (realm is not ("tenant" or "platform")) return Refuse(request);

        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password)) return Refuse(request);

        LoginRow? user = null;

        await using (var conn = await _db.OpenPreAuthConnectionAsync(ct))
        {
            await using var cmd = new NpgsqlCommand(
                "SELECT user_id, tenant_id, password_hash FROM identity.find_login_user(@email, @realm)", conn);

            cmd.Parameters.AddWithValue("email", request.Email);
            cmd.Parameters.AddWithValue("realm", realm);
            await using var reader = await cmd.ExecuteReaderAsync(ct);

            if (await reader.ReadAsync(ct))
            {
                user = new LoginRow(
                    reader.GetGuid(0),
                    reader.IsDBNull(1) ? null : reader.GetGuid(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2));
            }
        }

        if (user is null) return Refuse(request);

        // Fail shut in BOTH directions: the customer door only mints a tenant session, the
        // platform door only a tenant-less one. The SQL's realm filter already excluded the
        // other row; this is the second wall, not a re-check of it.
        if (realm == "tenant" && user.Value.TenantId is null) return Refuse(request);
        if (realm == "platform" && user.Value.TenantId is not null) return Refuse(request);

        // A staff row may exist before its invitation is accepted (S5/S6): no hash yet, so no
        // login. It is the same denial as a wrong password, never an "activate me" oracle.
        if (user.Value.Hash is not { } hash) return Refuse(request);

        // The verify is the wrong-password burn itself: negated, it pays argon2id's
        // full cost before refusing (plan/07 §3 row 7 — no shortcuts in either lane).
        if (!PasswordHasher.Verify(request.Password, hash)) return Refuse(request); // wrong-password IS a failure: the streak counts it (row 5)

        _throttle.RecordSuccess(ThrottleKey(request));

        return await OpenSessionAsync(user.Value.UserId, user.Value.TenantId, ct);
    }

    public async Task<Result<LoginResult>> RefreshAsync(RefreshRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            return Result<LoginResult>.Failure(IdentityErrors.InvalidCredentials);
        }

        var hash = RefreshTokenMint.Hash(request.RefreshToken);

        RefreshRow? row = null;
        await using (var conn = await _db.OpenPreAuthConnectionAsync(ct))
        {
            await using var cmd = new NpgsqlCommand(
                "SELECT user_id, tenant_id, revoked_at, expires_at FROM identity.find_refresh_session(@h)", conn
            );
            cmd.Parameters.AddWithValue("h", hash);

            await using var reader = await cmd.ExecuteReaderAsync(ct);

            if (await reader.ReadAsync(ct))
            {
                row = new RefreshRow(
                    reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1), reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2), reader.GetFieldValue<DateTimeOffset>(3)
                );
            }
        }

        // Unknown and expired answer the SAME error: no oracle for guessing which one.
        // Replay detection MUST come below this line — an expired token is just cold.
        if (row is null || row.Value.ExpiresAt <= DateTime.UtcNow)
        {
            return Result<LoginResult>.Failure(IdentityErrors.InvalidCredentials);
        }

        if (row.Value.RevokedAt is not null)
        {
            await RevokeAllSessionsAsync(row.Value.UserId, ct);

            return Result<LoginResult>.Failure(IdentityErrors.InvalidCredentials);
        }

        {
            // The rotation runs in the USER scope (0035): per-user, not per-tenant. A staff
            // session has no tenant to name, and one customer can never touch another's lease.
            var (conn, tx) = await _db.OpenUserScopeAsync(row.Value.UserId, ct);

            try
            {
                await using var cmd = new NpgsqlCommand(
                    "UPDATE identity.refresh_tokens SET revoked_at = now() WHERE token_hash = @h;", conn, tx
                );

                cmd.Parameters.AddWithValue("h", hash);
                var n = await cmd.ExecuteNonQueryAsync(ct);

                if (n != 1)
                {
                    await tx.RollbackAsync(ct);
                    await RevokeAllSessionsAsync(row.Value.UserId, ct);

                    return Result<LoginResult>.Failure(IdentityErrors.InvalidCredentials);
                }

                await tx.CommitAsync(ct);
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

        return await OpenSessionAsync(row.Value.UserId, row.Value.TenantId, ct);
    }

    public async Task<Result<Unit>> LogoutAsync(RefreshRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
            return Result<Unit>.Success(Unit.Value); // idempotent: nothing to revoke is already revoked

        var hash = RefreshTokenMint.Hash(request.RefreshToken);

        RotatedRow? row = null;
        await using (var conn = await _db.OpenPreAuthConnectionAsync(ct))
        {
            await using var cmd = new NpgsqlCommand(
                "SELECT user_id, tenant_id, revoked_at FROM identity.find_refresh_session(@h)", conn);
            cmd.Parameters.AddWithValue("h", hash);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (await reader.ReadAsync(ct))
                row = new RotatedRow(reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1),
                    reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2));
        }

        if (row is null || row.Value.RevokedAt is not null)
            return Result<Unit>.Success(Unit.Value); // idempotent: dead/unknown = nothing to do

        // Logout revokes EXACTLY the presented session — the user's other devices stay alive.
        // User scope: the row belongs to this user, in either realm.
        var (private_conn, private_tx) = await _db.OpenUserScopeAsync(row.Value.UserId, ct);
        try
        {
            await using var cmd = new NpgsqlCommand(
                "UPDATE identity.refresh_tokens SET revoked_at = now() WHERE token_hash = @h;", private_conn, private_tx);
            cmd.Parameters.AddWithValue("h", hash);
            await cmd.ExecuteNonQueryAsync(ct);
            await private_tx.CommitAsync(ct);
            return Result<Unit>.Success(Unit.Value);
        }
        catch { await private_tx.RollbackAsync(ct); throw; }
        finally { await private_conn.DisposeAsync(); }
    }

    public async Task<Result<Unit>> ChangePasswordAsync(Guid userId, ChangePasswordRequest request, CancellationToken ct = default)
    {
        // Self-service (spec 09b S2c): the caller's own row, in either realm. There is no
        // tenant or target parameter to spoof — the self invariant is structural.
        //
        // Two different facts, two different answers (spec 07 S1): a blank current
        // password is a credential denial (401, the login body); a null/short new
        // password is a rule violation (400 weak_password), exactly as reset-confirm
        // answers it. The wrong-current verify below keeps the 401 to itself.
        if (string.IsNullOrWhiteSpace(request.CurrentPassword))
            return Result<Unit>.Failure(IdentityErrors.InvalidCredentials);

        if (request.NewPassword is null || request.NewPassword.Length < 8)
            return Result<Unit>.Failure(IdentityErrors.WeakPassword);

        var (conn, tx) = await _db.OpenUserScopeAsync(userId, ct);

        try
        {
            string? stored = null;

            await using (var cmd = new NpgsqlCommand(
                "SELECT password_hash FROM identity.users WHERE id = @u;", conn, tx
            ))
            {
                cmd.Parameters.AddWithValue("u", userId);

                await using var reader = await cmd.ExecuteReaderAsync(ct);

                if (await reader.ReadAsync(ct)) stored = reader.GetString(0);
            }

            if (stored is null || !PasswordHasher.Verify(request.CurrentPassword, stored))
            {
                return Result<Unit>.Failure(IdentityErrors.InvalidCredentials); // wrong current password gets the login answer, never a change
            }

            await using (var cmd = new NpgsqlCommand(
                "UPDATE identity.users SET password_hash = @h WHERE id = @u;", conn, tx
            ))
            {
                cmd.Parameters.AddWithValue("u", userId);
                cmd.Parameters.AddWithValue("h", PasswordHasher.Hash(request.NewPassword));

                await cmd.ExecuteNonQueryAsync(ct);
            }

            await using (var cmd = new NpgsqlCommand(
                "UPDATE identity.refresh_tokens SET revoked_at = now() WHERE user_id = @u AND revoked_at IS NULL;", conn, tx
            ))
            {
                cmd.Parameters.AddWithValue("u", userId);
                await cmd.ExecuteNonQueryAsync(ct);

            }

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

    public async Task<Result<Unit>> SetOwnLocaleAsync(Guid userId, string locale, CancellationToken ct = default)
    {
        // Same rule as the tenant door (FR-06): only the two shipped locales.
        if (locale is not ("ar" or "en"))
            return Result<Unit>.Failure(IdentityErrors.InvalidLocale);

        // User scope, WHERE id = @u only: a caller changes their own preference and
        // cannot name anyone else's row (spec 09b S2c).
        var (conn, tx) = await _db.OpenUserScopeAsync(userId, ct);
        try
        {
            await using var cmd = new NpgsqlCommand(
                "UPDATE identity.users SET locale = @l WHERE id = @u;", conn, tx);
            cmd.Parameters.AddWithValue("l", locale);
            cmd.Parameters.AddWithValue("u", userId);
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

    public async Task<Result<Unit>> RequestPasswordResetAsync(ResetPasswordRequest request, CancellationToken ct = default)
    {
        var email = request.Email?.Trim().ToLowerInvariant();

        if (string.IsNullOrWhiteSpace(email)) return Result<Unit>.Success(Unit.Value);

        var key = $"ip:{request.ClientIp ?? "unknown"}|account:{email}";
        _throttle.RecordFailure(key);
        var band = _throttle.DelaySeconds(key);

        if (band > 0) return Result<Unit>.Failure($"{IdentityErrors.LoginBackoff}:{band}");

        Guid? userId = null;
        string? locale = null;

        await using (var conn = await _db.OpenPreAuthConnectionAsync(ct))
        {

            // Realm-keyed like login (S2b): a staff row has no tenant and must still be
            // resettable — that is how an invitation sets its first password.
            await using var cmd = new NpgsqlCommand("SELECT user_id, locale FROM identity.find_login_user(@email, @realm)", conn);
            cmd.Parameters.AddWithValue("email", email);
            cmd.Parameters.AddWithValue("realm", request.Realm == "platform" ? "platform" : "tenant");

            await using var reader = await cmd.ExecuteReaderAsync(ct);

            if (await reader.ReadAsync(ct))
            {
                userId = reader.GetGuid(0);
                locale = reader.GetString(1);
            }
        }

        // No tenant guard: the user scope reaches a staff row (tenant-less) and a customer
        // row alike. The realm filter above keeps the platform door off a customer account.
        if (userId is not null && locale is not null)
        {           
            var presented = PasswordResetTokenMint.New();

        var (tconn, tTx) = await _db.OpenUserScopeAsync(userId.Value, ct);
        try
        {
            await using var  insert = new NpgsqlCommand(""""
                INSERT INTO identity.password_reset_tokens (user_id, token_hash, expires_at)
                VALUES (@u, @h, now() + @ttl);
            """", tconn, tTx);

            insert.Parameters.AddWithValue("u", userId.Value);
            insert.Parameters.AddWithValue("h", PasswordResetTokenMint.Hash(presented));
            insert.Parameters.AddWithValue("ttl", PasswordResetTokenMint.Ttl);

            await insert.ExecuteNonQueryAsync(ct);
            await tTx.CommitAsync(ct);

        } catch {
            await tTx.RollbackAsync(ct);
            throw;
         } finally
            {
                await tconn.DisposeAsync();
            }
        
        var (subject, body) = ResetMailTemplate.Render(locale, presented);

        await _sender.SendAsync(new EmailMessage(email, subject, body), ct);

        }

        EnumerationArmor.Burn("nabd:reset-request-burn");
        return Result<Unit>.Success(Unit.Value);
        
    }
    
    public async Task<Result<Unit>> ConfirmPasswordResetAsync(ResetConfirmRequest request, CancellationToken ct = default)
    {
        var presented = request.Token?.Trim();
        // C4 (2026-11-27): store the secret EXACTLY as chosen. Trimming here made
        // this door the only one that altered the password — it was stored trimmed
        // and could not be typed back at login (which never trims), a silent
        // lockout; and the length gate measured the trimmed form, so padding was
        // free. Login and ChangePassword already hash what was typed.
        var NewPassword = request.NewPassword;
        if(NewPassword is null || NewPassword.Length < 8) return Result<Unit>.Failure(IdentityErrors.WeakPassword);

        if(string.IsNullOrWhiteSpace(presented)) return Result<Unit>.Failure(IdentityErrors.ResetTokenDead);


        var hash = PasswordResetTokenMint.Hash(presented);

        (Guid UserId, Guid? TenantId, DateTimeOffset ExpiresAt, DateTimeOffset? UsedAt)? row = null;


        await using (var conn = await _db.OpenPreAuthConnectionAsync(ct))
        {
            await using var cmd = new NpgsqlCommand("SELECT user_id, tenant_id, expires_at, used_at FROM identity.find_reset_token(@h)",conn);

            cmd.Parameters.AddWithValue("h", hash);

            await using var reader = await cmd.ExecuteReaderAsync(ct);
            
            if(await reader.ReadAsync(ct))
            {
                row = (
                  reader.GetGuid(0),
                  reader.IsDBNull(1) ? null : reader.GetGuid(1),
                  reader.GetFieldValue<DateTimeOffset>(2),
                  reader.IsDBNull(3)? null : reader.GetFieldValue<DateTimeOffset>(3)
                );
            }
        }

        if(row is null || row.Value.UsedAt is not null || row.Value.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            return Result<Unit>.Failure(IdentityErrors.ResetTokenDead);
        }

        // The token row already knows the user (confirm is realm-blind). User scope, so a
        // staff first password can be set through the same lane.
        var (tConn, tTx) = await _db.OpenUserScopeAsync(row.Value.UserId, ct);
        try
        {
            await using (var setPassword = new NpgsqlCommand(
                "UPDATE identity.users SET password_hash = @h WHERE id = @u;", tConn, tTx
            ))
            {
                setPassword.Parameters.AddWithValue("h", PasswordHasher.Hash(NewPassword));
                setPassword.Parameters.AddWithValue("u", row.Value.UserId);
                await setPassword.ExecuteNonQueryAsync(ct);
            }

            await using (var consume = new NpgsqlCommand(
                "UPDATE identity.password_reset_tokens SET used_at = now() WHERE token_hash = @h AND used_at IS NULL;", tConn, tTx
            ))
            {
                consume.Parameters.AddWithValue("h", hash);

                var consumed = await consume.ExecuteNonQueryAsync(ct);
                if(consumed != 1)
                {
                    await tTx.RollbackAsync(ct);
                    return Result<Unit>.Failure(IdentityErrors.ResetTokenDead);
                }
            }

            await using (var revoke = new NpgsqlCommand(
                "UPDATE identity.refresh_tokens SET revoked_at = now() WHERE user_id = @u AND revoked_at IS NULL;", tConn, tTx
            ))
            {
                revoke.Parameters.AddWithValue("u", row.Value.UserId);
                await revoke.ExecuteNonQueryAsync(ct);
            }

            await tTx.CommitAsync(ct);
            
        return Result<Unit>.Success(Unit.Value);
        }
        catch (System.Exception)
        {
            await tTx.RollbackAsync(ct);
            throw;
        }
        finally
        {
            await tConn.DisposeAsync();
        }

    }
    // Helpers

    private async Task RevokeAllSessionsAsync(Guid userId, CancellationToken ct)
    {
        var (conn, tx) = await _db.OpenUserScopeAsync(userId, ct);
        try
        {
            await using var cmd = new NpgsqlCommand(
                "UPDATE identity.refresh_tokens SET revoked_at = now() WHERE user_id = @u AND revoked_at IS NULL;", conn, tx);
            cmd.Parameters.AddWithValue("u", userId);
            await cmd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch { await tx.RollbackAsync(ct); throw; }
        finally { await conn.DisposeAsync(); }
    }

    private static string MintAccessToken(Guid userId, Guid? tenantId, string role)
    {
        var hex = Environment.GetEnvironmentVariable("NABD_JWT_SECRET") ?? throw new InvalidOperationException("NABD_JWT_SECRET must be set (NFR-08: 12-factor).");

        var key = new SymmetricSecurityKey(Convert.FromHexString(hex)) { KeyId = "nabd-p1" };

        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var claims = new List<Claim>
        {
            new("sub", userId.ToString()),
            new("roles", role),
        };

        if (tenantId is { } tid)
        {
            claims.Add(new Claim("tid", tid.ToString()));
            claims.Add(new Claim("scope", "tenant"));
        }
        else
        {
            // A staff token names no tenant at all: the absence of tid is the realm.
            claims.Add(new Claim("scope", "platform"));
        }

        var token = new JwtSecurityToken(
            issuer: "nabd-identity",
            audience: "nabd-api",
            claims: claims,
            notBefore: DateTime.UtcNow,
            expires: DateTime.UtcNow.AddMinutes(15),
            signingCredentials: creds
        );

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private async Task<Result<LoginResult>> OpenSessionAsync(Guid userId, Guid? tenantId, CancellationToken ct)
    {
        // The LOGIN scope, not a user-only one: for a tenant it must still see the tenant's
        // own gate and its user_roles row. Staff gets app.current_user alone (no tenant
        // exists), which is why the platform branch skips the gate.
        var (conn, tx) = await _db.OpenSessionScopeAsync(userId, tenantId, ct);

        if (tenantId is { } gateTenant)
        {
            bool active;
            await using (var gate = new NpgsqlCommand("SELECT is_active FROM identity.tenants WHERE id = @t", conn, tx))
            {
                gate.Parameters.AddWithValue("t", gateTenant);
                var v = await gate.ExecuteScalarAsync(ct);
                active = v is bool b && b;
            }

            // spec 06 — the disabled-tenant gate. Placement is deliberate (phases/P1 spec 06):
            // AFTER password verify (wrong-password and disabled-tenant stay confusable to an
            // observer probing tenant state through password feedback), BEFORE token issue
            // (a disabled tenant's user leaves with NO session: no refresh, no access token).
            // The truth about the disable is visible server-side, never to the caller.
            if (!active)
            {
                return Result<LoginResult>.Failure(IdentityErrors.TenantDisabled);
            }
        }

        try
        {
            string? email = null, locale = null, displayName = null;
            string? role = null;

            if (tenantId is { } tid)
            {
                // Tenant: exactly one role row, or refuse. The COALESCE('viewer') fallback is
                // dead (S2b): a user with zero or two role rows is never silently minted.
                await using var cmd = new NpgsqlCommand("""
                    SELECT u.email::text, u.display_name, u.locale, r.role_code
                      FROM identity.users u
                      JOIN identity.user_roles r ON r.user_id = u.id AND r.tenant_id = u.tenant_id
                     WHERE u.id = @u AND u.tenant_id = @t
                    """, conn, tx);
                cmd.Parameters.AddWithValue("u", userId);
                cmd.Parameters.AddWithValue("t", tid);

                await using var reader = await cmd.ExecuteReaderAsync(ct);

                if (await reader.ReadAsync(ct))
                {
                    email = reader.GetString(0);
                    displayName = reader.GetString(1);
                    locale = reader.GetString(2);
                    role = reader.GetString(3);

                    // A second row cannot exist (uq_user_roles_one_per_user), but if the
                    // invariant is ever weakened the answer is a refusal, not first-match.
                    if (await reader.ReadAsync(ct)) email = null;
                }
            }
            else
            {
                // Platform: the role IS the realm. No tenant row, no tenant gate.
                await using var cmd = new NpgsqlCommand("""
                    SELECT email::text, display_name, locale FROM identity.users
                     WHERE id = @u AND tenant_id IS NULL
                    """, conn, tx);
                cmd.Parameters.AddWithValue("u", userId);

                await using var reader = await cmd.ExecuteReaderAsync(ct);

                if (await reader.ReadAsync(ct))
                {
                    email = reader.GetString(0);
                    displayName = reader.GetString(1);
                    locale = reader.GetString(2);
                    role = "platform_admin";
                }
            }

            if (email is null || role is null)
            {
                return Result<LoginResult>.Failure(IdentityErrors.InvalidCredentials);
            }

            var presented = RefreshTokenMint.New();
            await using (var cmd = new NpgsqlCommand("""
                INSERT INTO identity.refresh_tokens (user_id, token_hash, expires_at) VALUES (@u, @h, now()+ interval '7 days');
                """, conn, tx))
            {
                cmd.Parameters.AddWithValue("u", userId);
                cmd.Parameters.AddWithValue("h", RefreshTokenMint.Hash(presented));

                await cmd.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);

            return Result<LoginResult>.Success(new LoginResult(

                User: new UserSnapshot(userId, tenantId, email, role, locale!, displayName),
                AccessToken: MintAccessToken(userId, tenantId, role),
                RefreshToken: presented
            ));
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

    private Result<LoginResult> Refuse(LoginRequest request)
    {
        // row 5 discipline: EVERY denial is counted (banded attempts included, so a
        // hammering bot escalates its own band), then the band is computed from the
        // NEW streak — the 5th recorded failure is the first to answer 1s, doubling on.
        // row 7 discipline stays: success is never banded (verify runs first and the
        // reset-on-success at LoginAsync 51 keeps the honest door reachable forever).
        var key = ThrottleKey(request);
        _throttle.RecordFailure(key);
        var band = _throttle.DelaySeconds(key);

        if (band > 0)
            return Result<LoginResult>.Failure($"{IdentityErrors.LoginBackoff}:{band}"); // 429-ish, band in body

        EnumerationArmor.Burn(request.Password);   // row 7: pay argon2id's full cost before refusing
        return Result<LoginResult>.Failure(IdentityErrors.InvalidCredentials);
    }

    private static string ThrottleKey(LoginRequest request)
    {
        return $"ip:{request.ClientIp ?? "unknown"}|account:{request.Email?.Trim().ToLowerInvariant()}";
    }

    private readonly record struct LoginRow(Guid UserId, Guid? TenantId, string? Hash);
    private readonly record struct RefreshRow(Guid UserId, Guid? TenantId, DateTimeOffset? RevokedAt, DateTimeOffset ExpiresAt);
    private readonly record struct RotatedRow(Guid UserId, Guid? TenantId, DateTimeOffset? RevokedAt);
}
