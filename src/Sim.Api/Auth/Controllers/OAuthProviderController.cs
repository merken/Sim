using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Sim.Api.Auth.Controllers;

/// <summary>
/// Generic OAuth 2.0 provider endpoints.
/// Point the OAuth client of the app under test at this base address.
/// </summary>
[ApiController]
[Route("auth/oauth")]
[EnableRateLimiting("sim")]
[ApiExplorerSettings(IgnoreApi = true)]
public class OAuthProviderController(AuthFlowHandler handler) : ControllerBase
{
    [HttpGet("authorize")]
    public Task<IActionResult> Authorize(CancellationToken cancellationToken) =>
        handler.AuthorizeAsync(AuthProviderType.OAuth, tenant: null, HttpContext, cancellationToken);

    [HttpPost("token")]
    public Task<IActionResult> Token(CancellationToken cancellationToken) =>
        handler.TokenAsync(AuthProviderType.OAuth, tenant: null, HttpContext, cancellationToken);

    [HttpGet("userinfo")]
    public Task<IActionResult> UserInfo(CancellationToken cancellationToken) =>
        handler.UserInfoAsync(AuthProviderType.OAuth, tenant: null, HttpContext, cancellationToken);
}
