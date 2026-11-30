using System.Security.Claims;
using Nabd.Identity.Contracts;

namespace Nabd.ApiHost.Auth;

public static class Caller
{
    public static CallerContext? FromUser(ClaimsPrincipal user)
    {
        var sub = user.FindFirst("sub")?.Value;
        var tid = user.FindFirst("tid")?.Value;
        var roles = user.FindAll("roles").Select(c => c.Value).ToArray();

        // scope=tenant is the tenant lane saying so (spec 09b S2b): a platform token has no
        // tid and a token minted before S2b has no scope — neither is a tenant caller, so
        // both are refused here (401, never a half-built caller).
        if (sub is null || tid is null || roles.Length == 0
            || user.FindFirst("scope")?.Value != "tenant"
            || !Guid.TryParse(sub, out var userId)
            || !Guid.TryParse(tid, out var tenantId))
            return null;   // fail-shut: a malformed claim set never becomes a caller

        return new CallerContext(userId, tenantId, roles);
    }

    /// <summary>
    /// The caller in the PLATFORM realm (spec 09b S3). Fail-shut and mutually exclusive
    /// with <see cref="FromUser"/>: requires `scope=platform`, REFUSES a `tid`, and accepts
    /// exactly one role, `platform_admin`. A token carrying both realms (or neither) is nobody.
    /// </summary>
    public static PlatformCaller? PlatformFromUser(ClaimsPrincipal user)
    {
        var sub = user.FindFirst("sub")?.Value;
        var scope = user.FindFirst("scope")?.Value;
        var roles = user.FindAll("roles").Select(c => c.Value).ToArray();

        if (sub is null || scope != "platform"
            || user.FindFirst("tid") is not null          // a staff token must NEVER carry a tenant
            || roles.Length != 1 || roles[0] != "platform_admin"
            || !Guid.TryParse(sub, out var userId))
            return null;

        return new PlatformCaller(userId, roles);
    }

    /// <summary>
    /// The caller's own id, in either realm (spec 09b S2c). No target, no tenant —
    /// that is the point: a staff token has no `tid`, and a self door must still answer.
    /// </summary>
    public static Guid? SelfUserId(ClaimsPrincipal user)
    {
        var scope = user.FindFirst("scope")?.Value;
        if (scope is not ("tenant" or "platform")) return null;
        return Guid.TryParse(user.FindFirst("sub")?.Value, out var id) ? id : null;
    }
}