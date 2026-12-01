using Microsoft.AspNetCore.Mvc;
using Nabd.ApiHost.Auth;
using Nabd.Identity.Contracts;

namespace Nabd.ApiHost.Controllers;

/// <summary>
/// P5 spec 09b S4 — the platform user manager's door. Every route is [PlatformAdmin] and
/// every action re-derives the caller with <see cref="Caller.PlatformFromUser"/> (no `tid`,
/// exactly one role). The realm is NEVER read from the request: this controller hard-codes
/// "tenant", S5's admins controller hard-codes "platform" — one door per intent, and no
/// client string can widen a query.
/// S4a landed list + create; S4b completes the surface with role / locale / delete.
/// </summary>
[ApiController]
[Route("api/v1/platform/users")]
public sealed class PlatformUsersController(IPlatformUsers users) : ControllerBase
{
    private const string TenantRealm = "tenant";

    [PlatformAdmin(Operations.UserListAll)]
    [HttpGet]
    public async Task<IActionResult> ListUsers(
        [FromQuery] int? limit = null, [FromQuery] int? offset = null, CancellationToken ct = default)
    {
        var caller = Caller.PlatformFromUser(User);
        if (caller is null) return Unauthorized();

        // limit 1–200 and offset ≥ 0 are clamped inside the function; passing them raw
        // means the clamp has ONE home (0037) instead of a C# copy that could drift.
        var result = await users.ListUsersAsync(caller, TenantRealm, limit ?? 50, offset ?? 0, ct);
        return result.IsSuccess ? Ok(result.Value) : Translate(result.Error!);
    }

    [PlatformAdmin(Operations.UserCreateAll)]
    [HttpPost("{tenantId:guid}")]
    public async Task<IActionResult> CreateUser(
        Guid tenantId, [FromBody] PlatformNewUserRequest body, CancellationToken ct)
    {
        var caller = Caller.PlatformFromUser(User);
        if (caller is null) return Unauthorized();

        var result = await users.CreateUserAsync(caller, body with { TenantId = tenantId }, ct);
        return result.IsSuccess ? Ok(result.Value) : Translate(result.Error!);
    }

    [PlatformAdmin(Operations.UserRoleSetAll)]
    [HttpPatch("{tenantId:guid}/{userId:guid}/role")]
    public async Task<IActionResult> SetUserRole(
        Guid tenantId, Guid userId, [FromBody] RoleChangeJson body, CancellationToken ct)
    {
        var caller = Caller.PlatformFromUser(User);
        if (caller is null) return Unauthorized();

        var result = await users.SetRoleAsync(caller, tenantId, userId, body.Role, ct);
        return result.IsSuccess ? Ok(result.Value) : Translate(result.Error!);
    }

    [PlatformAdmin(Operations.UserLocaleSetAll)]
    [HttpPatch("{tenantId:guid}/{userId:guid}/locale")]
    public async Task<IActionResult> SetUserLocale(
        Guid tenantId, Guid userId, [FromBody] LocaleUpdateJson body, CancellationToken ct)
    {
        var caller = Caller.PlatformFromUser(User);
        if (caller is null) return Unauthorized();

        var result = await users.SetLocaleAsync(caller, tenantId, userId, body.Locale, ct);
        return result.IsSuccess ? Ok(result.Value) : Translate(result.Error!);
    }

    [PlatformAdmin(Operations.UserDeleteAll)]
    [HttpDelete("{tenantId:guid}/{userId:guid}")]
    public async Task<IActionResult> DeleteUser(Guid tenantId, Guid userId, CancellationToken ct)
    {
        var caller = Caller.PlatformFromUser(User);
        if (caller is null) return Unauthorized();

        var result = await users.DeleteUserAsync(caller, tenantId, userId, ct);
        return result.IsSuccess ? NoContent() : Translate(result.Error!);
    }

    private IActionResult Translate(string error) => error switch
    {
        IdentityErrors.Forbidden => StatusCode(403, new { code = error }),
        IdentityErrors.CrossTenantTarget or IdentityErrors.UserNotFound or IdentityErrors.TenantNotFound
            => NotFound(new { code = error }),
        IdentityErrors.EmailTaken or IdentityErrors.RoleUnknown or IdentityErrors.LastAdmin
            or IdentityErrors.SelfDelete => Conflict(new { code = error }),
        _ => BadRequest(new { code = error }),
    };
}
