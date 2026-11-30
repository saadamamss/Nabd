using Nabd.SharedKernel;

namespace Nabd.Identity.Contracts;

/// <remarks>
/// <c>Realm</c> is decided by the ROUTE, never by the client: the customer controller hard-codes
/// "tenant" and the platform controller hard-codes "platform" (spec 09b). The default keeps every
/// existing caller compiling and is the customer realm, which is the only one this commit accepts.
/// </remarks>
public sealed record LoginRequest(string Email, string Password, string? ClientIp = null, string Realm = "tenant");

public sealed record LoginResult(UserSnapshot User, string AccessToken, string RefreshToken);

public sealed record RefreshRequest(string RefreshToken);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

/// <remarks>
/// The realm is the ROUTE's, exactly as <see cref="LoginRequest.Realm"/>: the customer door
/// hard-codes "tenant", the platform door "platform". A staff row has no tenant and must still
/// be resettable, or an invitation could never set a first password.
/// </remarks>
public sealed record ResetPasswordRequest(string Email, string? ClientIp = null, string Realm = "tenant");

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