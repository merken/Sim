using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Sim.Api.Security;

namespace Sim.Api.Auth;

/// <summary>
/// Implements the fake authorize, token, and userinfo flow for MSAL and OAuth providers.
/// Errors follow the RFC 6749 JSON shape. Codes, tokens, and verifiers never reach the logs.
/// </summary>
public class AuthFlowHandler(
    IFakeAuthProvidersStore providersStore,
    AuthorizationCodeStore codeStore,
    TokenSigner signer,
    ILogger<AuthFlowHandler> logger)
{
    private const string BearerPrefix = "Bearer ";

    // ---------- Authorize ----------

    /// <summary>
    /// Validates the authorize request, stores a single-use code,
    /// and redirects to the configured callback with the code and state.
    /// On a redirect_uri mismatch the handler returns an error and never redirects.
    /// </summary>
    public async Task<IActionResult> AuthorizeAsync(
        AuthProviderType providerType,
        string? tenant,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var query = http.Request.Query;
        string? clientId = query["client_id"];
        string? responseType = query["response_type"];
        string? redirectUri = query["redirect_uri"];
        string? state = query["state"];
        string? nonce = query["nonce"];
        string? scope = query["scope"];
        string? codeChallenge = query["code_challenge"];
        string? codeChallengeMethod = query["code_challenge_method"];
        string? responseMode = query["response_mode"];

        var provider = await providersStore.Find(tenant, clientId, providerType, cancellationToken);
        if (provider is null)
        {
            logger.LogWarning("Fake authorize: unknown client {clientId}", LogSanitizer.Sanitize(clientId));
            return OAuthError(StatusCodes.Status400BadRequest, "invalid_client", "Unknown client");
        }

        if (provider.TimeoutInMs > 0)
            await Task.Delay(provider.TimeoutInMs, cancellationToken);

        if (provider.Failure is not null && StageMatches(provider, "authorize"))
            return FailureError(provider.Failure);

        if (string.IsNullOrWhiteSpace(responseType) ||
            !responseType.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Contains("code", StringComparer.OrdinalIgnoreCase))
            return OAuthError(StatusCodes.Status400BadRequest, "unsupported_response_type",
                "Only response_type=code is supported");

        if (!string.IsNullOrEmpty(responseMode) &&
            !string.Equals(responseMode, "query", StringComparison.OrdinalIgnoreCase))
            return OAuthError(StatusCodes.Status400BadRequest, "unsupported_response_mode",
                "Only response_mode=query is supported");

        var target = redirectUri;
        if (string.IsNullOrWhiteSpace(target))
            target = provider.Callback;
        else if (!IsAllowedRedirect(provider, target!))
        {
            logger.LogWarning("Fake authorize: redirect_uri mismatch for client {clientId}",
                LogSanitizer.Sanitize(clientId));
            return OAuthError(StatusCodes.Status400BadRequest, "invalid_request", "redirect_uri mismatch");
        }

        if (!string.IsNullOrEmpty(codeChallenge))
        {
            var method = string.IsNullOrEmpty(codeChallengeMethod) ? "plain" : codeChallengeMethod!;
            if (!string.Equals(method, "S256", StringComparison.Ordinal))
                return OAuthError(StatusCodes.Status400BadRequest, "invalid_request",
                    "Unsupported code_challenge_method, only S256 is allowed");
        }
        else if (provider.PkceRequired)
            return OAuthError(StatusCodes.Status400BadRequest, "invalid_request",
                "PKCE code_challenge is required");

        var requestedScopes = SplitScopes(scope);
        if (requestedScopes.Length > 0 && provider.Scopes.Count > 0 &&
            requestedScopes.Any(s => !provider.Scopes.Contains(s, StringComparer.OrdinalIgnoreCase)))
            return OAuthError(StatusCodes.Status400BadRequest, "invalid_scope",
                "Requested scopes are not registered for this provider");

        var grantedScopes = requestedScopes.Length > 0
            ? string.Join(' ', requestedScopes)
            : string.Join(' ', provider.Scopes);

        var code = codeStore.IssueCode(
            provider.Id,
            provider.ClientId,
            provider.Tenant,
            target!,
            state,
            nonce,
            codeChallenge,
            provider.MockUser,
            grantedScopes,
            provider.CodeLifetimeSeconds);

        var location = QueryHelpers.AddQueryString(target!, "code", code.Code);
        if (!string.IsNullOrEmpty(state))
            location = QueryHelpers.AddQueryString(location, "state", state);

        logger.LogInformation(
            "Fake authorize ok for {providerType} {tenant} {clientId}",
            providerType.ToString(), LogSanitizer.Sanitize(tenant), LogSanitizer.Sanitize(clientId));

        return new RedirectResult(location);
    }

    // ---------- Token ----------

    /// <summary>
    /// Handles the token endpoint. Accepts form-encoded (RFC 6749) and JSON bodies.
    /// Supports authorization_code, refresh_token, and client_credentials grants.
    /// </summary>
    public async Task<IActionResult> TokenAsync(
        AuthProviderType providerType,
        string? tenant,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var parameters = await ReadTokenParametersAsync(http.Request, cancellationToken);

        parameters.TryGetValue("grant_type", out var grantType);
        parameters.TryGetValue("code", out var code);
        parameters.TryGetValue("redirect_uri", out var redirectUri);
        parameters.TryGetValue("client_id", out var clientId);
        parameters.TryGetValue("code_verifier", out var codeVerifier);
        parameters.TryGetValue("refresh_token", out var refreshToken);
        parameters.TryGetValue("scope", out var scope);

        var provider = await providersStore.Find(tenant, clientId, providerType, cancellationToken);
        if (provider is null)
        {
            logger.LogWarning("Fake token: unknown client {clientId}", LogSanitizer.Sanitize(clientId));
            return OAuthError(StatusCodes.Status400BadRequest, "invalid_client", "Unknown client");
        }

        if (provider.TimeoutInMs > 0)
            await Task.Delay(provider.TimeoutInMs, cancellationToken);

        if (provider.Failure is not null && StageMatches(provider, "token"))
            return FailureError(provider.Failure);

        return grantType?.ToLowerInvariant() switch
        {
            "authorization_code" =>
                await HandleAuthorizationCodeGrantAsync(provider, code, redirectUri, codeVerifier, http.Request),
            "refresh_token" =>
                await HandleRefreshTokenGrantAsync(provider, refreshToken, scope, http.Request),
            "client_credentials" =>
                await HandleClientCredentialsGrantAsync(provider, scope, http.Request),
            _ => OAuthError(StatusCodes.Status400BadRequest, "unsupported_grant_type",
                $"Grant type '{grantType}' is not supported")
        };
    }

    private async Task<IActionResult> HandleAuthorizationCodeGrantAsync(
        FakeAuthProvider provider,
        string? code,
        string? redirectUri,
        string? codeVerifier,
        HttpRequest httpContextRequest)
    {
        if (string.IsNullOrEmpty(code))
            return OAuthError(StatusCodes.Status400BadRequest, "invalid_request", "code is required");

        var record = codeStore.ConsumeCode(code!);
        if (record is null || record.ProviderId != provider.Id)
            return OAuthError(StatusCodes.Status400BadRequest, "invalid_grant", "Code is invalid or expired");

        if (!string.IsNullOrEmpty(record.PkceChallenge))
        {
            if (string.IsNullOrEmpty(codeVerifier))
                return OAuthError(StatusCodes.Status400BadRequest, "invalid_grant",
                    "code_verifier is required");

            if (!string.Equals(TokenSigner.ComputeS256Challenge(codeVerifier!), record.PkceChallenge,
                    StringComparison.Ordinal))
                return OAuthError(StatusCodes.Status400BadRequest, "invalid_grant",
                    "code_verifier does not match code_challenge");
        }

        if (!string.IsNullOrEmpty(redirectUri) &&
            !string.Equals(redirectUri, record.RedirectUri, StringComparison.Ordinal))
            return OAuthError(StatusCodes.Status400BadRequest, "invalid_grant", "redirect_uri mismatch");

        var issuer = BuildIssuer(provider, provider.Tenant, BuildOrigin(httpContextRequest));
        var tokens = await IssueTokensAsync(provider, record.Scopes, record.Nonce, issuer,
            includeRefreshToken: true, includeIdToken: true);

        logger.LogInformation("Fake token: issued tokens for client {clientId}",
            LogSanitizer.Sanitize(provider.ClientId));

        return new ObjectResult(tokens) { StatusCode = StatusCodes.Status200OK };
    }

    private async Task<IActionResult> HandleRefreshTokenGrantAsync(
        FakeAuthProvider provider,
        string? refreshToken,
        string? scope,
        HttpRequest httpContextRequest)
    {
        if (string.IsNullOrEmpty(refreshToken))
            return OAuthError(StatusCodes.Status400BadRequest, "invalid_request", "refresh_token is required");

        var record = codeStore.ConsumeRefreshToken(refreshToken!);
        if (record is null || record.ProviderId != provider.Id)
            return OAuthError(StatusCodes.Status400BadRequest, "invalid_grant",
                "Refresh token is invalid or expired");

        if (!string.IsNullOrEmpty(scope))
        {
            var granted = SplitScopes(record.Scopes);
            var requested = SplitScopes(scope);
            if (requested.Any(s => !granted.Contains(s, StringComparer.OrdinalIgnoreCase)))
                return OAuthError(StatusCodes.Status400BadRequest, "invalid_scope",
                    "Requested scopes exceed the granted scopes");
        }

        var issuer = BuildIssuer(provider, provider.Tenant, BuildOrigin(httpContextRequest));
        var tokens = await IssueTokensAsync(provider, record.Scopes, nonce: null, issuer,
            includeRefreshToken: true, includeIdToken: false);

        return new ObjectResult(tokens) { StatusCode = StatusCodes.Status200OK };
    }

    private async Task<IActionResult> HandleClientCredentialsGrantAsync(
        FakeAuthProvider provider,
        string? scope,
        HttpRequest httpContextRequest)
    {
        var requestedScopes = SplitScopes(scope);

        if (requestedScopes.Length > 0 && provider.Scopes.Count > 0 &&
            requestedScopes.Any(s => !provider.Scopes.Contains(s, StringComparer.OrdinalIgnoreCase)))
            return OAuthError(StatusCodes.Status400BadRequest, "invalid_scope",
                "Requested scopes are not registered for this provider");

        var grantedScopes = requestedScopes.Length > 0
            ? string.Join(' ', requestedScopes)
            : string.Join(' ', provider.Scopes);

        var issuer = BuildIssuer(provider, provider.Tenant, BuildOrigin(httpContextRequest));
        var tokens = await IssueTokensAsync(provider, grantedScopes, nonce: null, issuer,
            includeRefreshToken: false, includeIdToken: false);

        return new ObjectResult(tokens) { StatusCode = StatusCodes.Status200OK };
    }

    // ---------- UserInfo ----------

    /// <summary>
    /// Returns the mock user claims for a Bearer access token.
    /// Resolves opaque tokens from the store and validates JWT signatures against the provider keys.
    /// </summary>
    public async Task<IActionResult> UserInfoAsync(
        AuthProviderType providerType,
        string? tenant,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        var authHeader = http.Request.Headers["Authorization"].ToString();
        if (string.IsNullOrWhiteSpace(authHeader) ||
            !authHeader.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            http.Response.Headers["WWW-Authenticate"] = "Bearer";
            return OAuthError(StatusCodes.Status401Unauthorized, "invalid_request",
                "A Bearer access token is required");
        }

        var token = authHeader[BearerPrefix.Length..].Trim();
        var candidates = await providersStore.FindAll(tenant, providerType, cancellationToken);

        var opaque = codeStore.FindOpaqueToken(token);
        if (opaque is not null && candidates.Any(c => c.Id == opaque.ProviderId))
            return UserClaims(opaque.User, opaque.Scopes, opaque.Tenant);

        foreach (var provider in candidates)
        {
            if (TryValidateJwt(token, provider, out var scopes, out _))
                return UserClaims(provider.MockUser, scopes, provider.Tenant);
        }

        return OAuthError(StatusCodes.Status401Unauthorized, "invalid_token", "Token is invalid or expired");
    }

    // ---------- Token issuing ----------

    private async Task<OAuthTokenResponse> IssueTokensAsync(
        FakeAuthProvider provider,
        string scopes,
        string? nonce,
        string issuer,
        bool includeRefreshToken,
        bool includeIdToken)
    {
        var now = DateTime.UtcNow;
        var expires = provider.ForceExpiredTokens
            ? now.AddSeconds(-60)
            : now.AddSeconds(provider.AccessTokenLifetimeSeconds);
        var notBefore = provider.ForceExpiredTokens ? now.AddSeconds(-120) : now;

        var audience = BuildAudience(provider, scopes);

        string accessToken;
        if (provider.SignTokens)
        {
            accessToken = signer.CreateJwt(provider.SigningKey, provider.KeyId, issuer, audience,
                BuildTokenClaims(provider, scopes), notBefore, expires);
        }
        else
        {
            var opaque = codeStore.IssueOpaqueToken(provider.Id, provider.ClientId, provider.Tenant,
                provider.MockUser, scopes, expires);
            accessToken = opaque.Token;
        }

        string? idToken = null;
        var wantsIdToken = includeIdToken &&
                           (provider.ProviderType == AuthProviderType.Msal ||
                            SplitScopes(scopes).Contains("openid", StringComparer.OrdinalIgnoreCase));
        if (wantsIdToken)
        {
            var idTokenClaims = BuildTokenClaims(provider, scopes);
            if (!string.IsNullOrEmpty(nonce))
                idTokenClaims["nonce"] = nonce;

            idToken = signer.CreateJwt(provider.SigningKey, provider.KeyId, issuer, provider.ClientId,
                idTokenClaims, notBefore, expires);
        }

        string? refreshToken = null;
        if (includeRefreshToken)
            refreshToken = codeStore.IssueRefreshToken(provider.Id, provider.ClientId, provider.Tenant,
                provider.MockUser, scopes).Token;

        var expiresIn = (int)Math.Clamp((expires - now).TotalSeconds, int.MinValue, int.MaxValue);

        return await Task.FromResult(new OAuthTokenResponse
        {
            AccessToken = accessToken,
            TokenType = "Bearer",
            ExpiresIn = expiresIn,
            RefreshToken = refreshToken,
            IdToken = idToken,
            Scope = string.IsNullOrEmpty(scopes) ? null : scopes
        });
    }

    private IDictionary<string, object?> BuildTokenClaims(FakeAuthProvider provider, string scopes)
    {
        var user = provider.MockUser;
        var claims = new Dictionary<string, object?>
        {
            ["scp"] = scopes,
            ["roles"] = user.Roles
        };

        if (provider.ProviderType == AuthProviderType.Msal)
        {
            claims["oid"] = user.ObjectId;
            // AAD id tokens carry a pairwise subject claim. OIDC validators require it.
            claims["sub"] = user.ObjectId;
            claims["upn"] = user.Upn;
            claims["preferred_username"] = user.Upn;
            claims["name"] = user.Name;
            claims["tid"] = provider.Tenant;
            claims["appid"] = provider.ClientId;
            claims["azp"] = provider.ClientId;
            claims["ver"] = "2.0";
        }
        else
        {
            claims["sub"] = user.ObjectId;
            claims["name"] = user.Name;
            claims["preferred_username"] = user.Upn;
            if (!string.IsNullOrEmpty(provider.Tenant))
                claims["tid"] = provider.Tenant;
        }

        if (user.Upn.Contains('@'))
            claims["email"] = user.Upn;

        foreach (var (key, value) in user.ExtraClaims)
            claims[key] = value;

        return claims;
    }

    /// <summary>
    /// Builds the token audience. MSAL access tokens use the resource audience
    /// (api://scope-host for api:// scopes), otherwise the client id.
    /// </summary>
    private static string BuildAudience(FakeAuthProvider provider, string scopes)
    {
        if (provider.ProviderType == AuthProviderType.Msal)
        {
            foreach (var scope in SplitScopes(scopes))
            {
                if (scope.StartsWith("api://", StringComparison.OrdinalIgnoreCase))
                {
                    var withoutScheme = scope["api://".Length..];
                    var slash = withoutScheme.IndexOf('/');
                    return slash >= 0 ? $"api://{withoutScheme[..slash]}" : scope;
                }
            }
        }

        return provider.ClientId;
    }

    // ---------- Helpers ----------

    private IActionResult UserClaims(MockUserProfile user, string scopes, string? tenant)
    {
        var claims = new Dictionary<string, object?>
        {
            ["sub"] = user.ObjectId,
            ["oid"] = user.ObjectId,
            ["upn"] = user.Upn,
            ["preferred_username"] = user.Upn,
            ["name"] = user.Name
        };

        if (user.Upn.Contains('@'))
            claims["email"] = user.Upn;

        if (!string.IsNullOrEmpty(tenant))
            claims["tid"] = tenant;

        if (!string.IsNullOrEmpty(scopes))
            claims["scp"] = scopes;

        if (user.Roles.Count > 0)
            claims["roles"] = user.Roles;

        foreach (var (key, value) in user.ExtraClaims)
            claims[key] = value;

        return new ObjectResult(claims) { StatusCode = StatusCodes.Status200OK };
    }

    /// <summary>
    /// Verifies a JWT signature against the provider key and reads exp and scp.
    /// Returns false when the token is malformed, badly signed, or expired.
    /// </summary>
    private static bool TryValidateJwt(string token, FakeAuthProvider provider, out string scopes, out DateTime expires)
    {
        scopes = string.Empty;
        expires = DateTime.MinValue;

        var parts = token.Split('.');
        if (parts.Length != 3)
            return false;

        try
        {
            var signingInput = Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}");
            var signature = TokenSigner.Base64UrlDecode(parts[2]);
            if (!provider.SigningKey.VerifyData(signingInput, signature, HashAlgorithmName.SHA256,
                    RSASignaturePadding.Pkcs1))
                return false;

            using var document = JsonDocument.Parse(TokenSigner.Base64UrlDecode(parts[1]));
            var root = document.RootElement;

            if (!root.TryGetProperty("exp", out var exp) || exp.ValueKind != JsonValueKind.Number)
                return false;

            expires = DateTimeOffset.FromUnixTimeSeconds(exp.GetInt64()).UtcDateTime;
            if (expires <= DateTime.UtcNow)
                return false;

            if (root.TryGetProperty("scp", out var scp) && scp.ValueKind == JsonValueKind.String)
                scopes = scp.GetString() ?? string.Empty;

            return true;
        }
        catch (FormatException)
        {
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Builds the issuer for a provider. It must match the value in the discovery document.
    /// </summary>
    private static string BuildIssuer(FakeAuthProvider provider, string? tenant, string origin) =>
        provider.ProviderType == AuthProviderType.Msal
            ? $"{origin}/auth/msal/{tenant}/v2.0"
            : $"{origin}/auth/oauth";

    private static string BuildOrigin(HttpRequest request) =>
        $"{request.Scheme}://{request.Host.Value ?? "localhost"}";

    private static bool IsAllowedRedirect(FakeAuthProvider provider, string redirectUri) =>
        string.Equals(provider.Callback, redirectUri, StringComparison.Ordinal) ||
        provider.AdditionalCallbacks.Any(c => string.Equals(c, redirectUri, StringComparison.Ordinal));

    private static bool StageMatches(FakeAuthProvider provider, string stage) =>
        string.Equals(provider.FailureStage, stage, StringComparison.OrdinalIgnoreCase);

    private static string[] SplitScopes(string? scope) =>
        string.IsNullOrEmpty(scope)
            ? Array.Empty<string>()
            : scope.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private IActionResult FailureError(string failure) => failure switch
    {
        "server_error" => OAuthError(StatusCodes.Status500InternalServerError, failure, "Simulated provider failure"),
        "temporarily_unavailable" =>
            OAuthError(StatusCodes.Status503ServiceUnavailable, failure, "Simulated provider failure"),
        _ => OAuthError(StatusCodes.Status400BadRequest, failure, "Simulated provider failure")
    };

    private static IActionResult OAuthError(int statusCode, string error, string? description) =>
        new ObjectResult(new OAuthErrorResponse { Error = error, ErrorDescription = description })
        {
            StatusCode = statusCode
        };

    /// <summary>Reads token parameters from a form-encoded body (RFC 6749) or a JSON body.</summary>
    private static async Task<Dictionary<string, string>> ReadTokenParametersAsync(
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (request.HasFormContentType)
        {
            var form = await request.ReadFormAsync(cancellationToken);
            foreach (var entry in form)
                result[entry.Key] = entry.Value.ToString();

            return result;
        }

        if (request.ContentLength is > 0 &&
            request.ContentType?.Contains("application/json", StringComparison.OrdinalIgnoreCase) == true)
        {
            try
            {
                using var document = await JsonDocument.ParseAsync(request.Body, cancellationToken: cancellationToken);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                    foreach (var property in document.RootElement.EnumerateObject())
                        if (property.Value.ValueKind == JsonValueKind.String)
                            result[property.Name] = property.Value.GetString()!;
            }
            catch (JsonException)
            {
                // Treat an invalid JSON body as "no parameters provided".
            }
        }

        return result;
    }
}
