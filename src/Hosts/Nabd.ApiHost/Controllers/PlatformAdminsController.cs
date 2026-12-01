using Microsoft.AspNetCore.Mvc;
using Nabd.ApiHost.Auth;
using Nabd.Identity.Contracts;

namespace Nabd.ApiHost.Controllers;

/// <summary>
/// P5 spec 09b S5 — the staff surface's door. Every route is [PlatformAdmin] and every
/// action re-derives the caller with <see cref="Caller.PlatformFromUser"/> (no `tid`,
/// exactly one role). S5a lands list + invite; S5b adds update + delete.
/// </summary>
[ApiController]
[Route("api/v1/platform/admins")]
public sealed class PlatformAdminsController(IPlatformAdmins admins) : ControllerBase
{
    [PlatformAdmin(Operations.PlatformAdminList)]
    [HttpGet]
    public async Task<IActionResult> ListAdmins(CancellationToken ct = default)
    {
        var caller = Caller.PlatformFromUser(User);
        if (caller is null) return Unauthorized();

        var result = await admins.ListAsync(caller, ct);
        return result.IsSuccess ? Ok(result.Value) : Translate(result.Error!);
    }

    [PlatformAdmin(Operations.PlatformAdminCreate)]
    [HttpPost]
    public async Task<IActionResult> InviteAdmin(
        [FromBody] PlatformNewAdminRequest body, CancellationToken ct = default)
    {
        var caller = Caller.PlatformFromUser(User);
        if (caller is null) return Unauthorized();

        var result = await admins.InviteAsync(caller, body, ct);
        return result.IsSuccess
            ? Created($"/api/v1/platform/admins/{result.Value.UserId}", result.Value)
            : Translate(result.Error!);
    }

    [PlatformAdmin(Operations.PlatformAdminUpdate)]
    [HttpPatch("{userId:guid}")]
    public async Task<IActionResult> UpdateAdmin(
        Guid userId, [FromBody] PlatformAdminUpdateRequest body, CancellationToken ct = default)
    {
        var caller = Caller.PlatformFromUser(User);
        if (caller is null) return Unauthorized();

        var result = await admins.UpdateAsync(caller, userId, body.DisplayName, body.Locale, ct);
        return result.IsSuccess ? Ok(result.Value) : Translate(result.Error!);
    }

    [PlatformAdmin(Operations.PlatformAdminDelete)]
    [HttpDelete("{userId:guid}")]
    public async Task<IActionResult> DeleteAdmin(Guid userId, CancellationToken ct = default)
    {
        var caller = Caller.PlatformFromUser(User);
        if (caller is null) return Unauthorized();

        var result = await admins.DeleteAsync(caller, userId, ct);
        return result.IsSuccess ? NoContent() : Translate(result.Error!);
    }

    private IActionResult Translate(string error) => error switch
    {
        IdentityErrors.Forbidden => StatusCode(403, new { code = error }),
        IdentityErrors.UserNotFound or IdentityErrors.TenantNotFound
            => NotFound(new { code = error }),
        IdentityErrors.EmailTaken or IdentityErrors.LastAdmin => Conflict(new { code = error }),
        _ => BadRequest(new { code = error }),
    };
}
