using Nabd.SharedKernel;

namespace Nabd.Identity.Contracts;

/// <remarks>
/// One door: email is globally unique, so the row this address resolves to names its own realm
/// (<c>tenant_id</c> NULL = platform staff). The client never supplies a realm — spec 09b.
/// </remarks>
public sealed record LoginRequest(string Email, string Password, string? ClientIp = null);

public sealed record LoginResult(UserSnapshot User, string AccessToken, string RefreshToken);

public sealed record RefreshRequest(string RefreshToken);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

/// <remarks>
/// One door, realm-blind like login: the address resolves to exactly one row, staff or customer.
/// A staff row has no tenant and must still be resettable, or an invitation could never set a
/// first password.
/// </remarks>
public sealed record ResetPasswordRequest(string Email, string? ClientIp = null);

public sealed record ResetConfirmRequest(string Token, string NewPassword);

public sealed record EmailMessage(string To, string Subject, string BodyText);

public interface IUserAuthentication
{
    Task<Result<LoginResult>> LoginAsync(LoginRequest request, CancellationToken ct = default);

    Task<Result<LoginResult>> RefreshAsync(RefreshRequest request, CancellationToken ct = default);

    Task<Result<Unit>> LogoutAsync(RefreshRequest request, CancellationToken ct = default);

    /// <summary>
    /// Self-service (spec 09b S2c): the caller changes THEIR OWN password. There is no
    /// target parameter on purpose — the invariant is structural, not a comparison.
    /// </summary>
    Task<Result<Unit>> ChangePasswordAsync(Guid userId, ChangePasswordRequest request, CancellationToken ct = default);

    /// <summary>The caller's own language preference, in either realm (spec 09b S2c).</summary>
    Task<Result<Unit>> SetOwnLocaleAsync(Guid userId, string locale, CancellationToken ct = default);

    Task<Result<Unit>> RequestPasswordResetAsync(ResetPasswordRequest request, CancellationToken ct = default);

    Task<Result<Unit>> ConfirmPasswordResetAsync(ResetConfirmRequest request, CancellationToken ct = default);
}


public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken ct = default);
}