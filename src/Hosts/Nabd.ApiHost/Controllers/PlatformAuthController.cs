namespace Nabd.ApiHost.Controllers;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nabd.Identity.Contracts;

/// <summary>
/// The staff session lane (P5 spec 09b S2b): login / refresh / logout / reset for an account
/// with no tenant. One controller, one cookie, one hard-coded realm — the mirror of the
/// customer door, never a second implementation of it (the service method is identical).
/// The two cookie names are deliberate: one human may hold both accounts in one browser, and
/// signing into one realm must not silently kill the other.
/// </summary>
[ApiController]
[Route("api/v1/platform/auth")]
public sealed class PlatformAuthController(IUserAuthentication auth, IWebHostEnvironment env) : ControllerBase
{
    // Scoped to the platform auth doors — same reasoning as nabd_refresh.
    private const string RefreshCookie = "nabd_platform_refresh";
    private const string RefreshCookiePath = "/api/v1/platform/auth";

    private const string Realm = "platform";

    [AllowAnonymous]
    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] JsonLogin body, CancellationToken ct)
    {
        // realm is the ROUTE's, never the body's: this door is the platform realm (spec 09b).
        var result = await auth.LoginAsync(new LoginRequest(body.Email, body.Password, Request.HttpContext.Connection.RemoteIpAddress?.ToString(), Realm), ct);
        return result.IsSuccess ? Issue(result.Value) : Translate(result.Error!);
    }

    [AllowAnonymous]
    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh(CancellationToken ct)
    {
        var token = Request.Cookies[RefreshCookie];
        if (string.IsNullOrWhiteSpace(token))
            return Unauthorized(new { code = IdentityErrors.InvalidCredentials });

        var result = await auth.RefreshAsync(new RefreshRequest(token), ct);
        if (!result.IsSuccess)
        {
            ClearRefreshCookie(); // dead or replayed: do not keep presenting it
            return Translate(result.Error!);
        }

        return Issue(result.Value);
    }

    [AllowAnonymous]
    [HttpPost("logout")]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        var token = Request.Cookies[RefreshCookie];
        ClearRefreshCookie(); // idempotent: the browser forgets the session first
        if (string.IsNullOrWhiteSpace(token)) return NoContent();

        var result = await auth.LogoutAsync(new RefreshRequest(token), ct);
        return result.IsSuccess ? NoContent() : Translate(result.Error!);
    }

    [AllowAnonymous]
    [HttpPost("reset-password")]
    public async Task<IActionResult> ResetRequest([FromBody] JsonResetRequest body, CancellationToken ct = default)
    {
        var result = await auth.RequestPasswordResetAsync(
            new ResetPasswordRequest(body.Email, Request.HttpContext.Connection.RemoteIpAddress?.ToString(), Realm));

        // Anti-enumeration unchanged: 204 for every address, staff or not (T2.10).
        return result.IsSuccess ? NoContent() : Translate(result.Error!);
    }

    /// <summary>
    /// Same cookie laws as the customer door: HttpOnly, SameSite=Strict, path-scoped to the
    /// platform auth routes, session-scoped, Secure outside Development.
    /// </summary>
    private CookieOptions RefreshCookieOptions() => new()
    {
        HttpOnly = true,
        Secure = !env.IsDevelopment(),
        SameSite = SameSiteMode.Strict,
        Path = RefreshCookiePath,
        IsEssential = true,
    };

    private IActionResult Issue(LoginResult session)
    {
        Response.Cookies.Append(RefreshCookie, session.RefreshToken, RefreshCookieOptions());
        return Ok(new SessionResponse(session.User, session.AccessToken));
    }

    private void ClearRefreshCookie() =>
        Response.Cookies.Delete(RefreshCookie, RefreshCookieOptions());

    // Mirrors AuthController.Translate — one denial body per family (row 7).
    private IActionResult Translate(string error) => error switch
    {
        IdentityErrors.InvalidCredentials => Unauthorized(new { code = error }),
        _ when error.StartsWith(IdentityErrors.LoginBackoff) => StatusCode(429, new
        {
            code = IdentityErrors.LoginBackoff,
            delaySeconds = int.TryParse(error.Split(':')[^1], out var band) ? band : 0,
        }),
        IdentityErrors.ResetTokenDead => StatusCode(410, new { code = error }),
        IdentityErrors.WeakPassword => BadRequest(new { code = error }),
        IdentityErrors.TenantDisabled => StatusCode(403, new { code = error }),
        _ => BadRequest(new { code = error }),
    };
}
