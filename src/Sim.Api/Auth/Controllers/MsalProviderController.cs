using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Sim.Api.Auth.Controllers;

/// <summary>
/// Microsoft identity platform (MSAL) style provider endpoints for one tenant.
/// Point the MSAL authority of the app under test at /auth/msal/{tenant}.
/// MSAL expects an HTTPS authority, except for common localhost exceptions.
/// </summary>
[ApiController]
[Route("auth/msal/{tenant}")]
[EnableRateLimiting("sim")]
[ApiExplorerSettings(IgnoreApi = true)]
public class MsalProviderController(
    AuthFlowHandler handler,
    IFakeAuthProvidersStore providersStore,
    TokenSigner signer) : ControllerBase
{
    // OIDC discovery (v2.0 path and plain OIDC path).
    [HttpGet("v2.0/.well-known/openid-configuration")]
    [HttpGet(".well-known/openid-configuration")]
    public async Task<IActionResult> Discovery(string tenant, CancellationToken cancellationToken)
    {
        var providers = await providersStore.FindAll(tenant, AuthProviderType.Msal, cancellationToken);
        if (providers.Count == 0)
            return NotFound();

        var origin = BuildOrigin();
        var basePath = $"{origin}/auth/msal/{tenant}";
        var issuer = $"{basePath}/v2.0";

        var scopes = providers.SelectMany(p => p.Scopes).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (scopes.Count == 0)
            scopes = ["openid", "profile", "offline_access"];

        var document = new Dictionary<string, object>
        {
            ["issuer"] = issuer,
            ["authorization_endpoint"] = $"{basePath}/oauth2/v2.0/authorize",
            ["token_endpoint"] = $"{basePath}/oauth2/v2.0/token",
            ["jwks_uri"] = $"{basePath}/discovery/v2.0/keys",
            ["userinfo_endpoint"] = $"{basePath}/oidc/userinfo",
            ["response_types_supported"] = new[] { "code" },
            ["response_modes_supported"] = new[] { "query" },
            ["subject_types_supported"] = new[] { "pairwise" },
            ["id_token_signing_alg_values_supported"] = new[] { "RS256" },
            ["scopes_supported"] = scopes,
            ["token_endpoint_auth_methods_supported"] = new[] { "client_secret_post" },
            ["claims_supported"] = new[]
            {
                "sub", "oid", "upn", "preferred_username", "name", "email", "tid",
                "scp", "roles", "iss", "aud", "iat", "nbf", "exp", "nonce", "appid", "azp"
            },
            ["code_challenge_methods_supported"] = new[] { "S256" }
        };

        return new ObjectResult(document) { StatusCode = StatusCodes.Status200OK };
    }

    // JWKS public keys, one entry per provider of this tenant.
    [HttpGet("discovery/v2.0/keys")]
    public async Task<IActionResult> Jwks(string tenant, CancellationToken cancellationToken)
    {
        var providers = await providersStore.FindAll(tenant, AuthProviderType.Msal, cancellationToken);
        if (providers.Count == 0)
            return NotFound();

        var document = new Dictionary<string, object>
        {
            ["keys"] = providers.Select(p => (object)signer.BuildJwk(p.SigningKey, p.KeyId)).ToList()
        };

        return new ObjectResult(document) { StatusCode = StatusCodes.Status200OK };
    }

    // v2.0 paths and plain OIDC aliases.
    [HttpGet("oauth2/v2.0/authorize")]
    [HttpGet("authorize")]
    public Task<IActionResult> Authorize(string tenant, CancellationToken cancellationToken) =>
        handler.AuthorizeAsync(AuthProviderType.Msal, tenant, HttpContext, cancellationToken);

    [HttpPost("oauth2/v2.0/token")]
    [HttpPost("token")]
    public Task<IActionResult> Token(string tenant, CancellationToken cancellationToken) =>
        handler.TokenAsync(AuthProviderType.Msal, tenant, HttpContext, cancellationToken);

    [HttpGet("oidc/userinfo")]
    public Task<IActionResult> UserInfo(string tenant, CancellationToken cancellationToken) =>
        handler.UserInfoAsync(AuthProviderType.Msal, tenant, HttpContext, cancellationToken);

    private string BuildOrigin() => $"{Request.Scheme}://{Request.Host.Value ?? "localhost"}";
}
