using Nabd.SharedKernel;

namespace Nabd.Identity.Contracts;

// P5 spec 09b S5 — the platform admin manager: the staff surface itself. The app lane
// cannot work here at all (a staff row has no tenant, and the users policy hides it from
// every tenant scope and from its own user scope), so every write goes through a fixed
// definer function in 0038. The wall is not widened; the door is named and audited.

/// <summary>One staff account. No tenant by construction — that is what makes it staff.</summary>
/// <param name="Activated">False until the invited admin uses the reset link: the row has no
/// password hash, so the console must offer to resend the invitation (S7c).</param>
public sealed record PlatformAdminRow(
    Guid UserId, string Email, string DisplayName, string Locale, DateTimeOffset CreatedAt,
    bool Activated);

public sealed record PlatformNewAdminRequest(string Email, string DisplayName, string Locale = "en");

/// <summary>Editable fields only: email and password are not a console's business.</summary>
public sealed record PlatformAdminUpdateRequest(string DisplayName, string Locale = "en");

/// <summary>
/// FR-04 on the staff surface (owner ruling 2026-11-29 #6). S5a landed list + invite; S5b
/// completes update + delete. Every method asserts <see cref="PermissionMatrix.AssertPlatform"/>
/// first and writes ONE <c>platform.audit</c> line, success or refusal.
/// </summary>
public interface IPlatformAdmins
{
    Task<Result<IReadOnlyList<PlatformAdminRow>>> ListAsync(
        PlatformCaller acting, CancellationToken ct = default);

    /// <summary>
    /// Creates the row with NO usable password and sends the platform reset email: a
    /// password never travels through a console form to a second person. The row is
    /// refused at login until that email is used.
    /// </summary>
    Task<Result<PlatformAdminRow>> InviteAsync(
        PlatformCaller acting, PlatformNewAdminRequest request, CancellationToken ct = default);

    /// <summary>Name and locale only — email and password_hash never move here.</summary>
    Task<Result<PlatformAdminRow>> UpdateAsync(
        PlatformCaller acting, Guid userId, string displayName, string locale, CancellationToken ct = default);

    /// <summary>
    /// The last-admin rule is enforced INSIDE the database function, so deleting yourself
    /// is legal exactly when another admin exists — one rule, no second C# count to drift.
    /// </summary>
    Task<Result<Unit>> DeleteAsync(
        PlatformCaller acting, Guid userId, CancellationToken ct = default);
}
