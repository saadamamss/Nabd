using Nabd.SharedKernel;

namespace Nabd.Identity.Contracts;

// P5 spec 09b S5 — the platform admin manager: the staff surface itself. The app lane
// cannot work here at all (a staff row has no tenant, and the users policy hides it from
// every tenant scope and from its own user scope), so every write goes through a fixed
// definer function in 0038. The wall is not widened; the door is named and audited.

/// <summary>One staff account. No tenant by construction — that is what makes it staff.</summary>
public sealed record PlatformAdminRow(
    Guid UserId, string Email, string DisplayName, string Locale, DateTimeOffset CreatedAt);

public sealed record PlatformNewAdminRequest(string Email, string DisplayName, string Locale = "en");

/// <summary>
/// FR-04 on the staff surface (owner ruling 2026-11-29 #6). S5a lands list + invite; S5b
/// adds update + delete. Every method asserts <see cref="PermissionMatrix.AssertPlatform"/>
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
}
