using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Sim.Api.Auth;

namespace Sim.Api.Tests;

/// <summary>
/// Functional tests for the fake MSAL and OAuth provider routes.
/// </summary>
[TestClass]
public class FakeAuthTests : SimulationTestBase
{
    private const string ClientId = "11111111-2222-3333-4444-555555555555";
    private const string Callback = "http://localhost:3000/auth/callback";
    private const string MsalTenant = "contoso.onmicrosoft.com";
    private const string MockObjectId = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee";
    private const string PkceVerifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";

    private static string PkceChallenge =>
        TokenSigner.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(PkceVerifier)));

    [TestInitialize]
    public void SetUpTests()
    {
        base.SetUp(false);
    }

    // ---------- Setup plane ----------

    [TestMethod]
    public async Task AddMsalProvider_ReturnsId_AndIsListed()
    {
        var response = await AddAuthProviderAsync(MsalPayload());

        Assert.AreEqual(200, (int)response.StatusCode);
        var id = await ReadIdAsync(response);

        var listResponse = await SimulatorClient.GetAsync("/api/auth");
        Assert.AreEqual(200, (int)listResponse.StatusCode);
        using var list = JsonDocument.Parse(await listResponse.Content.ReadAsStringAsync());
        var provider = list.RootElement.EnumerateArray().Single();
        Assert.AreEqual(id, provider.GetProperty("id").GetGuid());
        Assert.AreEqual("Msal", provider.GetProperty("providerType").GetString());
        Assert.AreEqual(ClientId, provider.GetProperty("clientId").GetString());
    }

    [TestMethod]
    public async Task AddProvider_DefaultsDependOnProviderType()
    {
        await AddAuthProviderAsync(MsalPayload());
        await AddAuthProviderAsync(OAuthPayload());

        var listResponse = await SimulatorClient.GetAsync("/api/auth");
        using var list = JsonDocument.Parse(await listResponse.Content.ReadAsStringAsync());

        var msal = list.RootElement.EnumerateArray().Single(p => p.GetProperty("providerType").GetString() == "Msal");
        var oauth = list.RootElement.EnumerateArray().Single(p => p.GetProperty("providerType").GetString() == "OAuth");

        Assert.IsTrue(msal.GetProperty("signTokens").GetBoolean(), "MSAL signs tokens by default");
        Assert.IsTrue(msal.GetProperty("pkceRequired").GetBoolean(), "MSAL requires PKCE by default");
        Assert.IsFalse(oauth.GetProperty("signTokens").GetBoolean(), "OAuth uses opaque tokens by default");
        Assert.IsFalse(oauth.GetProperty("pkceRequired").GetBoolean(), "OAuth does not require PKCE by default");
    }

    [DataTestMethod]
    [DataRow("{}")]
    [DataRow("""{"provider":"azure","clientId":"x","callback":"http://localhost:3000/cb"}""")]
    [DataRow("""{"provider":"oauth","callback":"http://localhost:3000/cb"}""")]
    [DataRow("""{"provider":"oauth","clientId":"x"}""")]
    [DataRow("""{"provider":"oauth","clientId":"x","callback":"localhost:3000/cb"}""")]
    [DataRow("""{"provider":"oauth","clientId":"x","callback":"ftp://localhost/cb"}""")]
    [DataRow("""{"provider":"oauth","clientId":"x","callback":"http://user:pass@localhost/cb"}""")]
    [DataRow("""{"provider":"oauth","clientId":"x","callback":"http://localhost/cb#frag"}""")]
    [DataRow("""{"provider":"msal","clientId":"x","callback":"http://localhost:3000/cb"}""")]
    [DataRow("""{"provider":"oauth","clientId":"x","callback":"http://localhost:3000/cb","failure":"bogus"}""")]
    [DataRow("""{"provider":"oauth","clientId":"x","callback":"http://localhost:3000/cb","failureStage":"bogus"}""")]
    [DataRow("""{"provider":"oauth","clientId":"x","callback":"http://localhost:3000/cb","timeoutInMs":999999}""")]
    [DataRow("""{"provider":"oauth","clientId":"x","callback":"http://localhost:3000/cb","accessTokenLifetimeSeconds":0}""")]
    [DataRow("""{"provider":"oauth","clientId":"x","callback":"http://localhost:3000/cb","codeLifetimeSeconds":99999}""")]
    public async Task Validation_InvalidPayload_Returns400(string json)
    {
        var response = await SimulatorClient.PostAsync("/api/auth",
            new StringContent(json, Encoding.UTF8, "application/json"));

        Assert.AreEqual(400, (int)response.StatusCode, $"Expected 400 for payload: {json}");
    }

    [TestMethod]
    public async Task DeleteProvider_RemovesIt()
    {
        var addResponse = await AddAuthProviderAsync(OAuthPayload());
        var id = await ReadIdAsync(addResponse);

        var deleteResponse = await SimulatorClient.DeleteAsync($"/api/auth/{id}");
        Assert.AreEqual(200, (int)deleteResponse.StatusCode);

        var listResponse = await SimulatorClient.GetAsync("/api/auth");
        using var list = JsonDocument.Parse(await listResponse.Content.ReadAsStringAsync());
        Assert.AreEqual(0, list.RootElement.EnumerateArray().Count());
    }

    [TestMethod]
    public async Task DeleteAllProviders_PurgesEverything()
    {
        await AddAuthProviderAsync(MsalPayload());
        await AddAuthProviderAsync(OAuthPayload());

        var deleteResponse = await SimulatorClient.DeleteAsync("/api/auth");
        Assert.AreEqual(200, (int)deleteResponse.StatusCode);

        var listResponse = await SimulatorClient.GetAsync("/api/auth");
        using var list = JsonDocument.Parse(await listResponse.Content.ReadAsStringAsync());
        Assert.AreEqual(0, list.RootElement.EnumerateArray().Count());
    }

    [TestMethod]
    public async Task DeleteProvider_UnknownId_Returns200()
    {
        var response = await SimulatorClient.DeleteAsync($"/api/auth/{Guid.NewGuid()}");

        Assert.AreEqual(200, (int)response.StatusCode, "Deleting an unknown provider is a no-op, not an error");
    }

    // ---------- OAuth flow ----------

    [TestMethod]
    public async Task OAuth_Authorize_RedirectsWithCodeAndState()
    {
        await AddAuthProviderAsync(OAuthPayload());

        var response = await SimulatorClient.GetAsync(OAuthAuthorizeUrl(
            clientId: ClientId,
            extra: $"redirect_uri={Uri.EscapeDataString(Callback)}&state=xyz123&scope=openid%20profile"));

        Assert.AreEqual(302, (int)response.StatusCode);
        var location = response.Headers.Location!.ToString();
        Assert.StartsWith(Callback, location);
        Assert.IsFalse(string.IsNullOrEmpty(GetQueryValue(location, "code")));
        Assert.AreEqual("xyz123", GetQueryValue(location, "state"));
    }

    [TestMethod]
    public async Task OAuth_Authorize_WrongClientId_ReturnsInvalidClient_NoRedirect()
    {
        await AddAuthProviderAsync(OAuthPayload());

        var response = await SimulatorClient.GetAsync(OAuthAuthorizeUrl(clientId: "unknown-client"));

        Assert.AreEqual(400, (int)response.StatusCode);
        Assert.IsNull(response.Headers.Location, "A mismatched client must never get a redirect");
        Assert.AreEqual("invalid_client", await ReadOAuthErrorAsync(response));
    }

    [TestMethod]
    public async Task OAuth_Authorize_RedirectUriMismatch_ReturnsError_NoRedirect()
    {
        await AddAuthProviderAsync(OAuthPayload());

        var response = await SimulatorClient.GetAsync(OAuthAuthorizeUrl(
            clientId: ClientId,
            extra: $"redirect_uri={Uri.EscapeDataString("http://evil.example.com/steal")}"));

        Assert.AreEqual(400, (int)response.StatusCode);
        Assert.IsNull(response.Headers.Location, "A redirect_uri mismatch must never redirect");
        Assert.AreEqual("invalid_request", await ReadOAuthErrorAsync(response));
    }

    [TestMethod]
    public async Task OAuth_Authorize_UnsupportedResponseType_ReturnsError()
    {
        await AddAuthProviderAsync(OAuthPayload());

        var response = await SimulatorClient.GetAsync(OAuthAuthorizeUrl(
            clientId: ClientId,
            responseType: "token",
            extra: $"redirect_uri={Uri.EscapeDataString(Callback)}"));

        Assert.AreEqual(400, (int)response.StatusCode);
        Assert.AreEqual("unsupported_response_type", await ReadOAuthErrorAsync(response));
    }

    [TestMethod]
    public async Task OAuth_Authorize_UnsupportedResponseMode_ReturnsError()
    {
        await AddAuthProviderAsync(OAuthPayload());

        var response = await SimulatorClient.GetAsync(OAuthAuthorizeUrl(
            clientId: ClientId,
            extra: $"redirect_uri={Uri.EscapeDataString(Callback)}&response_mode=form_post"));

        Assert.AreEqual(400, (int)response.StatusCode);
        Assert.AreEqual("unsupported_response_mode", await ReadOAuthErrorAsync(response));
    }

    [TestMethod]
    public async Task OAuth_Authorize_ScopeOutsideRegistration_ReturnsInvalidScope()
    {
        await AddAuthProviderAsync(OAuthPayload());

        var response = await SimulatorClient.GetAsync(OAuthAuthorizeUrl(
            clientId: ClientId,
            extra: $"redirect_uri={Uri.EscapeDataString(Callback)}&scope=admin"));

        Assert.AreEqual(400, (int)response.StatusCode);
        Assert.AreEqual("invalid_scope", await ReadOAuthErrorAsync(response));
    }

    [TestMethod]
    public async Task OAuth_Token_CodeGrant_ReturnsTokens_AndCodeIsSingleUse()
    {
        await AddAuthProviderAsync(OAuthPayload());
        var code = await RunOAuthAuthorizeAsync();

        var (first, firstBody) = await RequestTokenAsync("/auth/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = ClientId,
            ["code"] = code,
            ["redirect_uri"] = Callback
        });

        Assert.AreEqual(200, (int)first.StatusCode);
        Assert.IsFalse(string.IsNullOrEmpty(firstBody.GetProperty("access_token").GetString()));
        Assert.AreEqual("Bearer", firstBody.GetProperty("token_type").GetString());
        Assert.IsTrue(firstBody.GetProperty("expires_in").GetInt32() > 0);
        Assert.IsFalse(string.IsNullOrEmpty(firstBody.GetProperty("refresh_token").GetString()));

        var (second, secondBody) = await RequestTokenAsync("/auth/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = ClientId,
            ["code"] = code,
            ["redirect_uri"] = Callback
        });

        Assert.AreEqual(400, (int)second.StatusCode, "A code is valid for one use only");
        Assert.AreEqual("invalid_grant", secondBody.GetProperty("error").GetString());
    }

    [TestMethod]
    public async Task OAuth_Token_RefreshGrant_RotatesTheRefreshToken()
    {
        await AddAuthProviderAsync(OAuthPayload());
        var code = await RunOAuthAuthorizeAsync();

        var (_, tokens) = await RequestTokenAsync("/auth/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = ClientId,
            ["code"] = code,
            ["redirect_uri"] = Callback
        });
        var oldRefresh = tokens.GetProperty("refresh_token").GetString()!;

        var (refreshed, refreshedBody) = await RequestTokenAsync("/auth/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = ClientId,
            ["refresh_token"] = oldRefresh
        });

        Assert.AreEqual(200, (int)refreshed.StatusCode);
        var newRefresh = refreshedBody.GetProperty("refresh_token").GetString();
        Assert.IsFalse(string.IsNullOrEmpty(newRefresh));
        Assert.AreNotEqual(oldRefresh, newRefresh, "Refresh tokens must rotate");

        var (reused, reusedBody) = await RequestTokenAsync("/auth/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = ClientId,
            ["refresh_token"] = oldRefresh
        });

        Assert.AreEqual(400, (int)reused.StatusCode, "A consumed refresh token is invalid");
        Assert.AreEqual("invalid_grant", reusedBody.GetProperty("error").GetString());
    }

    [TestMethod]
    public async Task OAuth_Token_ClientCredentials_ReturnsAccessTokenOnly()
    {
        await AddAuthProviderAsync(OAuthPayload());

        var (response, body) = await RequestTokenAsync("/auth/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = ClientId,
            ["scope"] = "openid profile"
        });

        Assert.AreEqual(200, (int)response.StatusCode);
        Assert.IsFalse(string.IsNullOrEmpty(body.GetProperty("access_token").GetString()));
        Assert.IsFalse(body.TryGetProperty("refresh_token", out _),
            "client_credentials must not issue refresh tokens");
        Assert.IsFalse(body.TryGetProperty("id_token", out _),
            "client_credentials must not issue id tokens");
    }

    [TestMethod]
    public async Task OAuth_Token_UnknownGrant_ReturnsUnsupportedGrantType()
    {
        await AddAuthProviderAsync(OAuthPayload());

        var (response, body) = await RequestTokenAsync("/auth/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["client_id"] = ClientId
        });

        Assert.AreEqual(400, (int)response.StatusCode);
        Assert.AreEqual("unsupported_grant_type", body.GetProperty("error").GetString());
    }

    [TestMethod]
    public async Task OAuth_Userinfo_OpaqueToken_ReturnsMockUserClaims()
    {
        await AddAuthProviderAsync(OAuthPayload());
        var accessToken = await RunOAuthCodeGrantAsync();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/auth/oauth/userinfo");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        var response = await SimulatorClient.SendAsync(request);

        Assert.AreEqual(200, (int)response.StatusCode);
        using var claims = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.AreEqual("oooooooo-oooo-oooo-oooo-oooooooooooo", claims.RootElement.GetProperty("sub").GetString());
        Assert.AreEqual("OAuth User", claims.RootElement.GetProperty("name").GetString());
        Assert.AreEqual("oauth.user@example.com", claims.RootElement.GetProperty("upn").GetString());
        Assert.AreEqual("oauth.user@example.com", claims.RootElement.GetProperty("email").GetString());
    }

    [TestMethod]
    public async Task OAuth_Userinfo_WithoutBearerHeader_Returns401()
    {
        await AddAuthProviderAsync(OAuthPayload());

        var response = await SimulatorClient.GetAsync("/auth/oauth/userinfo");

        Assert.AreEqual(401, (int)response.StatusCode);
        Assert.AreEqual("invalid_request", await ReadOAuthErrorAsync(response));
    }

    [TestMethod]
    public async Task OAuth_Authorize_AdditionalCallback_IsAccepted()
    {
        await AddAuthProviderAsync(OAuthPayload() with { AdditionalCallbacks = ["http://localhost:3000/extra"] });

        var response = await SimulatorClient.GetAsync(OAuthAuthorizeUrl(
            clientId: ClientId,
            extra: $"redirect_uri={Uri.EscapeDataString("http://localhost:3000/extra")}"));

        Assert.AreEqual(302, (int)response.StatusCode);
        Assert.StartsWith("http://localhost:3000/extra", response.Headers.Location!.ToString());
    }

    [TestMethod]
    public async Task OAuth_Authorize_EmptyRegisteredScopes_AcceptsAnyScope()
    {
        await AddAuthProviderAsync(OAuthPayload() with { Scopes = [] });

        var response = await SimulatorClient.GetAsync(OAuthAuthorizeUrl(
            clientId: ClientId,
            extra: $"redirect_uri={Uri.EscapeDataString(Callback)}&scope=admin"));

        Assert.AreEqual(302, (int)response.StatusCode, "An empty registered scope list accepts any scope");
    }

    [TestMethod]
    public async Task OAuth_Token_AcceptsJsonBody()
    {
        await AddAuthProviderAsync(OAuthPayload());
        var code = await RunOAuthAuthorizeAsync();

        var payload = new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = ClientId,
            ["code"] = code,
            ["redirect_uri"] = Callback
        };
        var response = await SimulatorClient.PostAsync("/auth/oauth/token",
            new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"));

        Assert.AreEqual(200, (int)response.StatusCode, "The token endpoint must accept a JSON body");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.IsFalse(string.IsNullOrEmpty(body.RootElement.GetProperty("access_token").GetString()));
    }

    [TestMethod]
    public async Task OAuth_Token_CodeGrant_WithOpenIdScope_IssuesIdToken()
    {
        await AddAuthProviderAsync(OAuthPayload());
        var code = await RunOAuthAuthorizeAsync();

        var (response, body) = await RequestTokenAsync("/auth/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = ClientId,
            ["code"] = code,
            ["redirect_uri"] = Callback
        });

        Assert.AreEqual(200, (int)response.StatusCode);
        Assert.IsTrue(body.TryGetProperty("id_token", out var idToken),
            "An OAuth code grant with the openid scope must issue an id_token");

        var claims = DecodeJwtPayload(idToken.GetString()!);
        Assert.AreEqual(ClientId, claims.GetProperty("aud").GetString());
        Assert.AreEqual("oooooooo-oooo-oooo-oooo-oooooooooooo", claims.GetProperty("sub").GetString());
        Assert.AreEqual("OAuth User", claims.GetProperty("name").GetString());
        StringAssert.Contains(claims.GetProperty("scp").GetString()!, "openid");
    }

    [TestMethod]
    public async Task OAuth_Token_AuthorizationCode_MissingCode_ReturnsInvalidRequest()
    {
        await AddAuthProviderAsync(OAuthPayload());

        var (response, body) = await RequestTokenAsync("/auth/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = ClientId
        });

        Assert.AreEqual(400, (int)response.StatusCode);
        Assert.AreEqual("invalid_request", body.GetProperty("error").GetString());
    }

    [TestMethod]
    public async Task OAuth_Token_UnknownClient_ReturnsInvalidClient()
    {
        await AddAuthProviderAsync(OAuthPayload());

        var (response, body) = await RequestTokenAsync("/auth/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = "unknown-client",
            ["code"] = "any-code",
            ["redirect_uri"] = Callback
        });

        Assert.AreEqual(400, (int)response.StatusCode);
        Assert.AreEqual("invalid_client", body.GetProperty("error").GetString());
    }

    [TestMethod]
    public async Task OAuth_Token_RefreshGrant_ScopeEscalation_ReturnsInvalidScope()
    {
        await AddAuthProviderAsync(OAuthPayload());
        var code = await RunOAuthAuthorizeAsync();

        var (_, tokens) = await RequestTokenAsync("/auth/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = ClientId,
            ["code"] = code,
            ["redirect_uri"] = Callback
        });
        var refreshToken = tokens.GetProperty("refresh_token").GetString()!;

        var (response, body) = await RequestTokenAsync("/auth/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = ClientId,
            ["refresh_token"] = refreshToken,
            ["scope"] = "admin"
        });

        Assert.AreEqual(400, (int)response.StatusCode);
        Assert.AreEqual("invalid_scope", body.GetProperty("error").GetString(),
            "A refresh must not escalate beyond the granted scopes");
    }

    [TestMethod]
    public async Task OAuth_Token_ClientCredentials_UnregisteredScope_ReturnsInvalidScope()
    {
        await AddAuthProviderAsync(OAuthPayload());

        var (response, body) = await RequestTokenAsync("/auth/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = ClientId,
            ["scope"] = "admin"
        });

        Assert.AreEqual(400, (int)response.StatusCode);
        Assert.AreEqual("invalid_scope", body.GetProperty("error").GetString());
    }

    [TestMethod]
    public async Task OAuth_Token_ExpiredCode_ReturnsInvalidGrant()
    {
        await AddAuthProviderAsync(OAuthPayload() with { CodeLifetimeSeconds = 1 });
        var code = await RunOAuthAuthorizeAsync();

        await Task.Delay(1500); // The code lifetime above is one second.

        var (response, body) = await RequestTokenAsync("/auth/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = ClientId,
            ["code"] = code,
            ["redirect_uri"] = Callback
        });

        Assert.AreEqual(400, (int)response.StatusCode);
        Assert.AreEqual("invalid_grant", body.GetProperty("error").GetString(),
            "An expired authorization code must be rejected");
    }

    // ---------- MSAL flow ----------

    [TestMethod]
    public async Task Msal_Discovery_PointsBackAtTheSimulator()
    {
        await AddAuthProviderAsync(MsalPayload());

        var response = await SimulatorClient.GetAsync(
            $"/auth/msal/{MsalTenant}/v2.0/.well-known/openid-configuration");
        Assert.AreEqual(200, (int)response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        var issuer = root.GetProperty("issuer").GetString()!;

        StringAssert.Contains(issuer, $"/auth/msal/{MsalTenant}/v2.0");

        // The endpoints sit on the tenant authority, not on the issuer.
        var basePath = issuer[..^"/v2.0".Length];
        Assert.AreEqual($"{basePath}/oauth2/v2.0/authorize", root.GetProperty("authorization_endpoint").GetString());
        Assert.AreEqual($"{basePath}/oauth2/v2.0/token", root.GetProperty("token_endpoint").GetString());
        Assert.AreEqual($"{basePath}/discovery/v2.0/keys", root.GetProperty("jwks_uri").GetString());
        Assert.AreEqual($"{basePath}/oidc/userinfo", root.GetProperty("userinfo_endpoint").GetString());

        // The plain OIDC discovery path must work too.
        var oidcResponse = await SimulatorClient.GetAsync(
            $"/auth/msal/{MsalTenant}/.well-known/openid-configuration");
        Assert.AreEqual(200, (int)oidcResponse.StatusCode);
    }

    [TestMethod]
    public async Task Msal_Discovery_UnknownTenant_Returns404()
    {
        await AddAuthProviderAsync(MsalPayload());

        var response = await SimulatorClient.GetAsync(
            "/auth/msal/unknown.onmicrosoft.com/v2.0/.well-known/openid-configuration");

        Assert.AreEqual(404, (int)response.StatusCode);
    }

    [TestMethod]
    public async Task Msal_Jwks_ReturnsRsaPublicKey()
    {
        await AddAuthProviderAsync(MsalPayload());

        var response = await SimulatorClient.GetAsync($"/auth/msal/{MsalTenant}/discovery/v2.0/keys");
        Assert.AreEqual(200, (int)response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var key = doc.RootElement.GetProperty("keys").EnumerateArray().Single();
        Assert.AreEqual("RSA", key.GetProperty("kty").GetString());
        Assert.AreEqual("RS256", key.GetProperty("alg").GetString());
        Assert.IsFalse(string.IsNullOrEmpty(key.GetProperty("n").GetString()));
        Assert.IsFalse(string.IsNullOrEmpty(key.GetProperty("e").GetString()));
        Assert.IsFalse(string.IsNullOrEmpty(key.GetProperty("kid").GetString()));
    }

    [TestMethod]
    public async Task Msal_Authorize_WithoutPkce_ReturnsInvalidRequest()
    {
        await AddAuthProviderAsync(MsalPayload());

        var response = await SimulatorClient.GetAsync(MsalAuthorizeUrl(
            clientId: ClientId,
            extra: $"redirect_uri={Uri.EscapeDataString(Callback)}&state=st1"));

        Assert.AreEqual(400, (int)response.StatusCode);
        Assert.AreEqual("invalid_request", await ReadOAuthErrorAsync(response));
    }

    [TestMethod]
    public async Task Msal_Authorize_PlainPkceMethod_ReturnsInvalidRequest()
    {
        await AddAuthProviderAsync(MsalPayload());

        var response = await SimulatorClient.GetAsync(MsalAuthorizeUrl(
            clientId: ClientId,
            extra: $"redirect_uri={Uri.EscapeDataString(Callback)}&code_challenge={PkceChallenge}&code_challenge_method=plain"));

        Assert.AreEqual(400, (int)response.StatusCode);
        Assert.AreEqual("invalid_request", await ReadOAuthErrorAsync(response));
    }

    [TestMethod]
    public async Task Msal_Token_PKceFlow_IssuesSignedIdToken()
    {
        await AddAuthProviderAsync(MsalPayload());

        var issuer = await ReadDiscoveryIssuerAsync();
        var code = await RunMsalAuthorizeAsync(nonce: "nonce-1", state: "state-1");

        var (response, body) = await RequestTokenAsync($"/auth/msal/{MsalTenant}/oauth2/v2.0/token",
            new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = ClientId,
                ["code"] = code,
                ["redirect_uri"] = Callback,
                ["code_verifier"] = PkceVerifier
            });

        Assert.AreEqual(200, (int)response.StatusCode);
        var idToken = body.GetProperty("id_token").GetString();
        Assert.IsFalse(string.IsNullOrEmpty(idToken), "MSAL providers must issue an id_token");

        var claims = DecodeJwtPayload(idToken!);
        Assert.AreEqual("nonce-1", claims.GetProperty("nonce").GetString(), "The nonce must be echoed");
        Assert.AreEqual(ClientId, claims.GetProperty("aud").GetString());
        Assert.AreEqual(issuer, claims.GetProperty("iss").GetString(), "The iss must match the discovery issuer");
        Assert.AreEqual(MockObjectId, claims.GetProperty("oid").GetString());
        Assert.AreEqual(MockObjectId, claims.GetProperty("sub").GetString(),
            "OIDC validators require a sub claim in the id token");
        Assert.AreEqual(MsalTenant, claims.GetProperty("tid").GetString());
        StringAssert.Contains(claims.GetProperty("scp").GetString()!, "openid");
        StringAssert.Contains(claims.GetProperty("scp").GetString()!, "profile");

        var jwk = await ReadFirstJwkAsync();
        AssertJwtSignatureIsValid(idToken!, jwk);
    }

    [TestMethod]
    public async Task Msal_Token_WrongCodeVerifier_ReturnsInvalidGrant()
    {
        await AddAuthProviderAsync(MsalPayload());
        var code = await RunMsalAuthorizeAsync();

        var (response, body) = await RequestTokenAsync($"/auth/msal/{MsalTenant}/oauth2/v2.0/token",
            new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = ClientId,
                ["code"] = code,
                ["redirect_uri"] = Callback,
                ["code_verifier"] = "wrong-verifier-wrong-verifier-wrong-verifier-123"
            });

        Assert.AreEqual(400, (int)response.StatusCode);
        Assert.AreEqual("invalid_grant", body.GetProperty("error").GetString());
    }

    [TestMethod]
    public async Task Msal_Userinfo_SignedToken_ReturnsMockUserClaims()
    {
        await AddAuthProviderAsync(MsalPayload());
        var accessToken = await RunMsalCodeGrantAsync();

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/auth/msal/{MsalTenant}/oidc/userinfo");
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        var response = await SimulatorClient.SendAsync(request);

        Assert.AreEqual(200, (int)response.StatusCode);
        using var claims = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.AreEqual(MockObjectId, claims.RootElement.GetProperty("oid").GetString());
        Assert.AreEqual("test.user@contoso.com", claims.RootElement.GetProperty("upn").GetString());
        Assert.AreEqual(MsalTenant, claims.RootElement.GetProperty("tid").GetString());
        CollectionAssert.Contains(claims.RootElement.GetProperty("roles").EnumerateArray()
            .Select(r => r.GetString()).ToList(), "reader");
    }

    [TestMethod]
    public async Task Msal_OidcAliasRoutes_Work()
    {
        await AddAuthProviderAsync(MsalPayload());

        var authorizeResponse = await SimulatorClient.GetAsync(MsalAuthorizeUrl(
            clientId: ClientId,
            route: "authorize",
            extra: $"redirect_uri={Uri.EscapeDataString(Callback)}&code_challenge={PkceChallenge}&code_challenge_method=S256"));
        Assert.AreEqual(302, (int)authorizeResponse.StatusCode);

        var code = GetQueryValue(authorizeResponse.Headers.Location!.ToString(), "code");
        var (response, _) = await RequestTokenAsync($"/auth/msal/{MsalTenant}/token",
            new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = ClientId,
                ["code"] = code,
                ["redirect_uri"] = Callback,
                ["code_verifier"] = PkceVerifier
            });
        Assert.AreEqual(200, (int)response.StatusCode);
    }

    [TestMethod]
    public async Task Msal_ForceExpiredTokens_IssuesExpiredAccessToken()
    {
        var payload = MsalPayload();
        await AddAuthProviderAsync(payload with { ForceExpiredTokens = true });
        var accessToken = await RunMsalCodeGrantAsync();

        var claims = DecodeJwtPayload(accessToken);
        var exp = DateTimeOffset.FromUnixTimeSeconds(claims.GetProperty("exp").GetInt64()).UtcDateTime;

        Assert.IsTrue(exp < DateTime.UtcNow.AddSeconds(-30), "The token must already be expired");
    }

    [TestMethod]
    public async Task Msal_AccessToken_Audience_UsesApiScopeResource()
    {
        await AddAuthProviderAsync(MsalPayload());

        var scope = Uri.EscapeDataString("openid profile api://contoso-api/.default");
        var authResponse = await SimulatorClient.GetAsync(MsalAuthorizeUrl(
            clientId: ClientId,
            extra: $"redirect_uri={Uri.EscapeDataString(Callback)}&scope={scope}" +
                   $"&code_challenge={PkceChallenge}&code_challenge_method=S256"));
        Assert.AreEqual(302, (int)authResponse.StatusCode);
        var code = GetQueryValue(authResponse.Headers.Location!.ToString(), "code");

        var (response, body) = await RequestTokenAsync($"/auth/msal/{MsalTenant}/oauth2/v2.0/token",
            new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = ClientId,
                ["code"] = code,
                ["redirect_uri"] = Callback,
                ["code_verifier"] = PkceVerifier
            });

        Assert.AreEqual(200, (int)response.StatusCode);
        var claims = DecodeJwtPayload(body.GetProperty("access_token").GetString()!);
        Assert.AreEqual("api://contoso-api", claims.GetProperty("aud").GetString(),
            "An api:// scope must become the access token audience");
    }

    [TestMethod]
    public async Task MockUser_ExtraClaims_AppearInIdToken()
    {
        await AddAuthProviderAsync(MsalPayload() with
        {
            MockUser = new MockUserRecord
            {
                ExtraClaims = new Dictionary<string, string> { ["department"] = "engineering" }
            }
        });

        var code = await RunMsalAuthorizeAsync();
        var (response, body) = await RequestTokenAsync($"/auth/msal/{MsalTenant}/oauth2/v2.0/token",
            new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = ClientId,
                ["code"] = code,
                ["redirect_uri"] = Callback,
                ["code_verifier"] = PkceVerifier
            });

        Assert.AreEqual(200, (int)response.StatusCode);
        var claims = DecodeJwtPayload(body.GetProperty("id_token").GetString()!);
        Assert.AreEqual("engineering", claims.GetProperty("department").GetString(),
            "Extra claims on the mock user must appear in the token");
    }

    // ---------- Failure simulation ----------

    [TestMethod]
    public async Task Failure_TokenStage_ServerError_BreaksOnlyTheTokenEndpoint()
    {
        await AddAuthProviderAsync(OAuthPayload() with { Failure = "server_error" });

        // The authorize endpoint must still work when the failure targets the token stage.
        var code = await RunOAuthAuthorizeAsync();

        var (response, body) = await RequestTokenAsync("/auth/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = ClientId,
            ["code"] = code,
            ["redirect_uri"] = Callback
        });

        Assert.AreEqual(500, (int)response.StatusCode);
        Assert.AreEqual("server_error", body.GetProperty("error").GetString());
    }

    [TestMethod]
    public async Task Failure_AuthorizeStage_ConsentRequired_BreaksAuthorize()
    {
        await AddAuthProviderAsync(OAuthPayload() with { Failure = "consent_required", FailureStage = "authorize" });

        var response = await SimulatorClient.GetAsync(OAuthAuthorizeUrl(
            clientId: ClientId,
            extra: $"redirect_uri={Uri.EscapeDataString(Callback)}"));

        Assert.AreEqual(400, (int)response.StatusCode);
        Assert.AreEqual("consent_required", await ReadOAuthErrorAsync(response));
    }

    [TestMethod]
    public async Task Failure_TemporarilyUnavailable_Returns503()
    {
        await AddAuthProviderAsync(OAuthPayload() with { Failure = "temporarily_unavailable" });

        var (response, body) = await RequestTokenAsync("/auth/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = ClientId
        });

        Assert.AreEqual(503, (int)response.StatusCode);
        Assert.AreEqual("temporarily_unavailable", body.GetProperty("error").GetString());
    }

    [TestMethod]
    public async Task TimeoutInMs_DelaysTheResponse()
    {
        await AddAuthProviderAsync(OAuthPayload() with { TimeoutInMs = 400 });

        var watch = Stopwatch.StartNew();
        await SimulatorClient.GetAsync(OAuthAuthorizeUrl(clientId: ClientId));
        watch.Stop();

        Assert.IsTrue(watch.ElapsedMilliseconds >= 300,
            $"Expected a delay of at least 300ms, got {watch.ElapsedMilliseconds}ms");
    }

    // ---------- Helpers ----------

    private record MsalPayloadRecord
    {
        public string Provider { get; init; } = "msal";
        public string Tenant { get; init; } = MsalTenant;
        public string ClientId { get; init; } = FakeAuthTests.ClientId;
        public string Callback { get; init; } = FakeAuthTests.Callback;
        public string[] Scopes { get; init; } = ["openid", "profile", "offline_access", "api://contoso-api/.default"];
        public MockUserRecord MockUser { get; init; } = new()
        {
            ObjectId = MockObjectId,
            Upn = "test.user@contoso.com",
            Name = "Test User",
            Roles = ["reader"]
        };
        public string? Failure { get; init; }
        public string? FailureStage { get; init; }
        public bool ForceExpiredTokens { get; init; }
        public int TimeoutInMs { get; init; }
    }

    private record MockUserRecord
    {
        public string ObjectId { get; init; } = MockObjectId;
        public string Upn { get; init; } = "test.user@contoso.com";
        public string Name { get; init; } = "Test User";
        public string[] Roles { get; init; } = ["reader"];
        public Dictionary<string, string>? ExtraClaims { get; init; }
    }

    private record OAuthPayloadRecord
    {
        public string Provider { get; init; } = "oauth";
        public string ClientId { get; init; } = FakeAuthTests.ClientId;
        public string Callback { get; init; } = FakeAuthTests.Callback;
        public string[] Scopes { get; init; } = ["openid", "profile"];
        public string[]? AdditionalCallbacks { get; init; }
        public int? CodeLifetimeSeconds { get; init; }
        public MockUserRecord MockUser { get; init; } = new()
        {
            ObjectId = "oooooooo-oooo-oooo-oooo-oooooooooooo",
            Upn = "oauth.user@example.com",
            Name = "OAuth User",
            Roles = ["user"]
        };
        public string? Failure { get; init; }
        public string? FailureStage { get; init; }
        public bool ForceExpiredTokens { get; init; }
        public int TimeoutInMs { get; init; }
    }

    private static MsalPayloadRecord MsalPayload() => new();

    private static OAuthPayloadRecord OAuthPayload() => new();

    private Task<HttpResponseMessage> AddAuthProviderAsync<T>(T model)
    {
        var json = JsonSerializer.Serialize(model, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        });
        return SimulatorClient.PostAsync("/api/auth", new StringContent(json, Encoding.UTF8, "application/json"));
    }

    private string OAuthAuthorizeUrl(string clientId, string responseType = "code", string extra = "") =>
        $"/auth/oauth/authorize?client_id={clientId}&response_type={responseType}" +
        (extra.Length > 0 ? $"&{extra}" : string.Empty);

    private string MsalAuthorizeUrl(string clientId, string route = "oauth2/v2.0/authorize", string extra = "") =>
        $"/auth/msal/{MsalTenant}/{route}?client_id={clientId}&response_type=code" +
        (extra.Length > 0 ? $"&{extra}" : string.Empty);

    /// <summary>Runs the OAuth authorize call and returns the code from the redirect.</summary>
    private async Task<string> RunOAuthAuthorizeAsync()
    {
        var response = await SimulatorClient.GetAsync(OAuthAuthorizeUrl(
            clientId: ClientId,
            extra: $"redirect_uri={Uri.EscapeDataString(Callback)}&scope=openid%20profile"));

        Assert.AreEqual(302, (int)response.StatusCode);
        return GetQueryValue(response.Headers.Location!.ToString(), "code");
    }

    /// <summary>Runs the full OAuth code grant and returns the access token.</summary>
    private async Task<string> RunOAuthCodeGrantAsync()
    {
        var code = await RunOAuthAuthorizeAsync();
        var (response, body) = await RequestTokenAsync("/auth/oauth/token", new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = ClientId,
            ["code"] = code,
            ["redirect_uri"] = Callback
        });

        Assert.AreEqual(200, (int)response.StatusCode);
        return body.GetProperty("access_token").GetString()!;
    }

    /// <summary>Runs the MSAL authorize call (with PKCE) and returns the code from the redirect.</summary>
    private async Task<string> RunMsalAuthorizeAsync(string? nonce = null, string? state = null)
    {
        var extra = $"redirect_uri={Uri.EscapeDataString(Callback)}" +
                    $"&scope=openid%20profile&code_challenge={PkceChallenge}&code_challenge_method=S256";
        if (nonce is not null)
            extra += $"&nonce={nonce}";
        if (state is not null)
            extra += $"&state={state}";

        var response = await SimulatorClient.GetAsync(MsalAuthorizeUrl(clientId: ClientId, extra: extra));

        Assert.AreEqual(302, (int)response.StatusCode);
        return GetQueryValue(response.Headers.Location!.ToString(), "code");
    }

    /// <summary>Runs the full MSAL code grant and returns the access token.</summary>
    private async Task<string> RunMsalCodeGrantAsync()
    {
        var code = await RunMsalAuthorizeAsync();
        var (response, body) = await RequestTokenAsync($"/auth/msal/{MsalTenant}/oauth2/v2.0/token",
            new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = ClientId,
                ["code"] = code,
                ["redirect_uri"] = Callback,
                ["code_verifier"] = PkceVerifier
            });

        Assert.AreEqual(200, (int)response.StatusCode);
        return body.GetProperty("access_token").GetString()!;
    }

    private async Task<(HttpResponseMessage Response, JsonElement Body)> RequestTokenAsync(
        string url,
        Dictionary<string, string> form)
    {
        var response = await SimulatorClient.PostAsync(url, new FormUrlEncodedContent(form));
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
        return (response, body);
    }

    private async Task<string> ReadOAuthErrorAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("error").GetString()!;
    }

    private async Task<string> ReadDiscoveryIssuerAsync()
    {
        var response = await SimulatorClient.GetAsync(
            $"/auth/msal/{MsalTenant}/v2.0/.well-known/openid-configuration");
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("issuer").GetString()!;
    }

    private async Task<JsonElement> ReadFirstJwkAsync()
    {
        var response = await SimulatorClient.GetAsync($"/auth/msal/{MsalTenant}/discovery/v2.0/keys");
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("keys").EnumerateArray().Single().Clone();
    }

    /// <summary>Reads the Guid id from a JSON response body such as "3fa85f64-...".</summary>
    private static async Task<Guid> ReadIdAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return Guid.Parse(doc.RootElement.GetString()!);
    }

    private static string GetQueryValue(string url, string name)
    {
        var queryIndex = url.IndexOf('?', StringComparison.Ordinal);
        if (queryIndex < 0)
            throw new InvalidOperationException($"No query string found in {url}");

        var queryString = url[(queryIndex + 1)..];
        var fragmentIndex = queryString.IndexOf('#', StringComparison.Ordinal);
        if (fragmentIndex >= 0)
            queryString = queryString[..fragmentIndex];

        foreach (var pair in queryString.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts.Length == 2 && parts[0] == name)
                return Uri.UnescapeDataString(parts[1]);
        }

        throw new InvalidOperationException($"Query parameter '{name}' not found in {url}");
    }

    private static JsonElement DecodeJwtPayload(string jwt)
    {
        var parts = jwt.Split('.');
        Assert.AreEqual(3, parts.Length, "Expected a signed JWT");
        using var doc = JsonDocument.Parse(TokenSigner.Base64UrlDecode(parts[1]));
        return doc.RootElement.Clone();
    }

    private static void AssertJwtSignatureIsValid(string jwt, JsonElement jwk)
    {
        var parts = jwt.Split('.');
        using var rsa = RSA.Create();
        rsa.ImportParameters(new RSAParameters
        {
            Modulus = TokenSigner.Base64UrlDecode(jwk.GetProperty("n").GetString()!),
            Exponent = TokenSigner.Base64UrlDecode(jwk.GetProperty("e").GetString()!)
        });

        var signingInput = Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}");
        Assert.IsTrue(rsa.VerifyData(signingInput, TokenSigner.Base64UrlDecode(parts[2]),
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1),
            "The JWT signature must validate against the published JWKS key");
    }
}
