namespace Nabd.ApiHost.Controllers;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nabd.ApiHost.Auth;
using Nabd.ApiHost.Signup;
using Nabd.Identity.Contracts;

public sealed record RoleChangeJson(string Role);
public sealed record LocaleUpdateJson(string Locale);

[ApiController]
[Route("api/v1/tenants")]
public sealed class IdentityController(
    ITenantRegistration registration,
    IUserManagement users,
    SignupRateLimiter signupLimiter) : ControllerBase
{
    [AllowAnonymous]
    [HttpPost]
    public async Task<IActionResult> Register([FromBody] RegisterTenantRequest request, CancellationToken ct)
    {
        // P7 spec 01 S2: the public door's per-address window. It counts attempts,
        // not successes — a refused caller has already spent the door's CPU and a
        // flood of invalid bodies is the same abuse as a flood of valid ones.
        var address = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        if (!signupLimiter.TryConsume(address, out var retryAfterSeconds))
        {
            // the body speaks `code` like every door; the header speaks HTTP to a
            // client that only reads headers (the ingest and feedback precedents).
            Response.Headers.RetryAfter = retryAfterSeconds.ToString();
            return StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                code = IdentityErrors.SignupRateLimited,
                retryAfterSeconds,
            });
        }

        var result = await registration.RegisterTenantAsync(request, ct);
        return result.IsSuccess ? Ok(result.Value) : Translate(result.Error!);

    }

    [TenantAdmin(Operations.UserCreate)]
    [HttpPost("{tenantId:guid}/users")]
    public async Task<IActionResult> CreateUser(Guid tenantId, [FromBody] NewUserRequest body, CancellationToken ct)
    {
        var caller = Caller.FromUser(User);
        if (caller is null) return Unauthorized();

        var request = body with { TargetTenantId = tenantId };

        var result = await users.CreateUserAsync(caller, request, ct);

        return result.IsSuccess ? Ok(result.Value) : Translate(result.Error!);
    }

    [Viewer(Operations.TenantRead)]
    [HttpGet("{tenantId:guid}")]
    public async Task<IActionResult> GetTenant(Guid tenantId, CancellationToken ct)
    {
        var caller = Caller.FromUser(User);

        if (caller is null) return Unauthorized();

        var result = await registration.GetTenantAsync(caller, tenantId, ct);

        return result.IsSuccess ? Ok(result.Value) : Translate(result.Error!);
    }

    [Viewer(Operations.UserRead)]
    [HttpGet("{tenantId:guid}/users")]
    public async Task<IActionResult> ListUsers(Guid tenantId, CancellationToken ct)
    {
        var caller = Caller.FromUser(User);

        if (caller is null) return Unauthorized();

        var result = await users.ListUsersAsync(caller, tenantId, ct);

        return result.IsSuccess ? Ok(result.Value) : Translate(result.Error!);
    }

    [TenantAdmin(Operations.UserDelete)]
    [HttpDelete("{tenantId:guid}/users/{userId:guid}")]
    public async Task<IActionResult> DeleteUser(Guid tenantId, Guid userId, CancellationToken ct)
    {
        var caller = Caller.FromUser(User);

        if (caller is null) return Unauthorized();

        var result = await users.DeleteUserAsync(caller, tenantId, userId, ct);

        return result.IsSuccess ? NoContent() : Translate(result.Error!);
    }

    [TenantAdmin(Operations.UserRoleSet)]
    [HttpPatch("{tenantId:guid}/users/{userId:guid}/roles")]
    public async Task<IActionResult> SetUserRole(Guid tenantId, Guid userId, [FromBody] RoleChangeJson body, CancellationToken ct)
    {
        var caller = Caller.FromUser(User);

        if (caller is null) return Unauthorized();

        var result = await users.SetUserRoleAsync(caller, new UserRoleChangeRequest(tenantId, userId, body.Role), ct);

        return result.IsSuccess ? Ok(result.Value) : Translate(result.Error!);
    }

    // P5 spec 09b S3: others-only; the caller's own language is /api/v1/auth/locale.
    [TenantAdmin(Operations.UserLocaleSetOthers)]
    [HttpPatch("{tenantId:guid}/users/{userId:guid}/locale")]
    public async Task<IActionResult> SetUserLocale(Guid tenantId, Guid userId, [FromBody] LocaleUpdateJson body, CancellationToken ct)
    {
        var caller = Caller.FromUser(User);

        if (caller is null) return Unauthorized();

        var result = await users.SetUserLocaleAsync(caller, new UserLocaleUpdateRequest(tenantId, userId, body.Locale), ct);

        return result.IsSuccess ? Ok(result.Value) : Translate(result.Error!);
    }

    private IActionResult Translate(string error) => error switch
    {
        IdentityErrors.Forbidden => StatusCode(403, new { code = error }),
        IdentityErrors.CrossTenantTarget or IdentityErrors.UserNotFound or IdentityErrors.TenantNotFound => NotFound(new { code = error }),
        IdentityErrors.EmailTaken or IdentityErrors.SlugTaken or IdentityErrors.LastAdmin or IdentityErrors.SelfDelete => Conflict(new { code = error }),
        _ => BadRequest(new { code = error }),
    };
}
