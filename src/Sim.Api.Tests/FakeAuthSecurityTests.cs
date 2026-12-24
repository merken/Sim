using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Sim.Api.Tests;

/// <summary>
/// Security tests for the fake auth provider routes:
/// API key protection on the setup route, reserved route prefixes, and token handling.
/// </summary>
[TestClass]
public class FakeAuthSecurityTests : SimulationTestBase
{
    private const string ApiKeyValue = "test-key-123";
    private const string ClientId = "11111111-2222-3333-4444-555555555555";
    private const string Callback = "http://localhost:3000/auth/callback";

    private static Dictionary<string, string?> WithApiKey() => new()
    {
        ["Simulator:ApiKey"] = ApiKeyValue
    };

    [TestInitialize]
    public void SetUpTests()
    {
        base.SetUp(false, WithApiKey());
    }

    private static StringContent OAuthProviderContent()
    {
        var payload = new
        {
            provider = "oauth",
            clientId = ClientId,
            callback = Callback
        };

        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });

        return new StringContent(json, Encoding.UTF8, "application/json");
    }

    private static HttpRequestMessage WithApiKey(HttpRequestMessage request)
    {
        request.Headers.Add("X-Simulator-Key", ApiKeyValue);
        return request;
    }

    [TestMethod]
    public async Task AddProvider_WithoutApiKey_Returns401()
    {
        var response = await SimulatorClient.PostAsync("/api/auth", OAuthProviderContent());

        Assert.AreEqual(401, (int)response.StatusCode);
    }

    [TestMethod]
    public async Task AddProvider_WithApiKey_Returns200()
    {
        var request = WithApiKey(new HttpRequestMessage(HttpMethod.Post, "/api/auth")
        {
            Content = OAuthProviderContent()
        });

        var response = await SimulatorClient.SendAsync(request);

        Assert.AreEqual(200, (int)response.StatusCode);
    }

    [TestMethod]
    public async Task DeleteProvider_WithoutApiKey_Returns401()
    {
        var response = await SimulatorClient.DeleteAsync($"/api/auth/{Guid.NewGuid()}");

        Assert.AreEqual(401, (int)response.StatusCode);
    }

    [TestMethod]
    public async Task DeleteAllProviders_WithoutApiKey_Returns401()
    {
        var response = await SimulatorClient.DeleteAsync("/api/auth");

        Assert.AreEqual(401, (int)response.StatusCode);
    }

    [TestMethod]
    public async Task GetProviders_WithoutApiKey_IsAllowed()
    {
        // Reads stay open, consistent with GET /api/simulations.
        var response = await SimulatorClient.GetAsync("/api/auth");

        Assert.AreEqual(200, (int)response.StatusCode);
    }

    [TestMethod]
    public async Task RuntimeAuthRoutes_DoNotRequireTheSimulatorApiKey()
    {
        // Provider routes serve the app under test, which does not know the simulator key.
        // An unknown client must get an OAuth error, not a 401 from the API key middleware.
        var response = await SimulatorClient.GetAsync(
            $"/auth/oauth/authorize?client_id=unknown&response_type=code");

        Assert.AreEqual(400, (int)response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.AreEqual("invalid_client", doc.RootElement.GetProperty("error").GetString());
    }

    [DataTestMethod]
    [DataRow("/auth/oauth/authorize")]
    [DataRow("/auth/msal/contoso.onmicrosoft.com/oauth2/v2.0/token")]
    [DataRow("/api/auth")]
    [DataRow("/api/auth/custom")]
    public async Task SimulationEntries_CannotShadowAuthRoutes(string route)
    {
        var model = new SimulationsDataEntryModel(route, "GET", SimulationsDataEntryModel.PersistenceAlways,
            SimulationsDataEntryModel.ResponseOK200, "ok", responseContentType: "text/plain");

        var json = JsonSerializer.Serialize(model, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        });

        var request = WithApiKey(new HttpRequestMessage(HttpMethod.Post, "/api/simulations")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        });

        var response = await SimulatorClient.SendAsync(request);

        Assert.AreEqual(400, (int)response.StatusCode, $"Route '{route}' must be rejected");
        var content = await response.Content.ReadAsStringAsync();
        Assert.Contains("is not allowed", content);
    }

    [TestMethod]
    public async Task Userinfo_WithGarbageToken_Returns401InvalidToken()
    {
        var addRequest = WithApiKey(new HttpRequestMessage(HttpMethod.Post, "/api/auth")
        {
            Content = OAuthProviderContent()
        });
        await SimulatorClient.SendAsync(addRequest);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/auth/oauth/userinfo");
        request.Headers.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "not-a-real-token");

        var response = await SimulatorClient.SendAsync(request);

        Assert.AreEqual(401, (int)response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.AreEqual("invalid_token", doc.RootElement.GetProperty("error").GetString());
    }
}
