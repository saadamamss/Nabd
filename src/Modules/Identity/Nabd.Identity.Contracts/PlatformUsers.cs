using Nabd.SharedKernel;

namespace Nabd.Identity.Contracts;

// P5 spec 09b S4 — the platform user manager: FR-04's five tenant-door verbs applied
// across the fleet, each on the audited platform lane (plan/04 §10, plan/07 §5/§9).
// One service, two doors: the platform methods reuse the tenant door's own cores, so
// "set a role" cannot mean two different things depending on who calls it.

/// <summary>One row of the fleet list; <c>TenantId</c> is null only in the platform realm.</summary>
public sealed record PlatformUserRow(
    Guid UserId, Guid? TenantId, string? TenantName, string Email,
    string DisplayName, string Locale, string Role, DateTimeOffset CreatedAt);

/// <summary><c>Total</c> is the fleet's true count, never the page's length — an empty page
/// past the end still reports it (the function returns a sentinel row with a null id).</summary>
public sealed record PlatformUserPage(IReadOnlyList<PlatformUserRow> Items, long Total);

/// <summary>The create body on the platform lane — the tenant comes from the route.</summary>
public sealed record PlatformNewUserRequest(
    Guid TenantId, string Email, string DisplayName, string RoleCode,
    string Password, string Locale = "en");

/// <summary>
/// FR-04 across the fleet (owner ruling 2026-11-29 #6). Every method asserts
/// <see cref="PermissionMatrix.AssertPlatform"/> first and writes ONE audit line,
/// success or refusal.
/// The surface is complete: list, create, role, locale, delete — the same five verbs
/// FR-04 gives a tenant admin, each on the platform row's own `.all` op.
/// </summary>
public interface IPlatformUsers
{
    Task<Result<PlatformUserPage>> ListUsersAsync(
        PlatformCaller acting, string realm, int limit, int offset, CancellationToken ct = default);

    Task<Result<UserSnapshot>> CreateUserAsync(
        PlatformCaller acting, PlatformNewUserRequest request, CancellationToken ct = default);

    /// <summary>`viewer` or `tenant_admin` only; the last-admin guard lives in the shared core.</summary>
    Task<Result<UserSnapshot>> SetRoleAsync(
        PlatformCaller acting, Guid tenantId, Guid userId, string roleCode, CancellationToken ct = default);

    Task<Result<UserSnapshot>> SetLocaleAsync(
        PlatformCaller acting, Guid tenantId, Guid userId, string locale, CancellationToken ct = default);

    /// <summary>Not a self-delete: the caller is staff and the target is a customer.</summary>
    Task<Result<Unit>> DeleteUserAsync(
        PlatformCaller acting, Guid tenantId, Guid userId, CancellationToken ct = default);
}
