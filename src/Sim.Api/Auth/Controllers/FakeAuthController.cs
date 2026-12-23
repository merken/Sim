using Microsoft.AspNetCore.Mvc;
using Sim.Api.Auth.Models;
using Sim.Api.Auth.Validators;
using Sim.Api.Security;
using Sim.Api.Validators;

namespace Sim.Api.Auth.Controllers;

/// <summary>
/// Setup route for fake authentication providers.
/// Write operations are protected by the Simulator:ApiKey, like /api/simulations.
/// </summary>
[ApiController]
[Route("api/auth")]
public class FakeAuthController(
    IFakeAuthProvidersStore providersStore,
    AuthorizationCodeStore codeStore,
    IValidator<FakeAuthProviderModel> validator,
    ILogger<FakeAuthController> logger) : Controller
{
    private const int DefaultAccessTokenLifetimeSeconds = 3600;
    private const int DefaultCodeLifetimeSeconds = 300;
    private const string DefaultUpn = "test.user@sim.local";
    private const string DefaultName = "Sim Test User";

    [HttpGet]
    public async Task<IActionResult> GetProviders(CancellationToken cancellationToken)
    {
        var providers = await providersStore.GetAll(cancellationToken);
        return Ok(providers);
    }

    [HttpPost]
    public async Task<IActionResult> AddProvider(
        [FromBody] FakeAuthProviderModel model,
        CancellationToken cancellationToken)
    {
        await validator.Validate(model, cancellationToken);

        if (!Enum.TryParse<AuthProviderType>(model.Provider.Trim(), ignoreCase: true, out var providerType))
            throw new ValidationException($"Provider '{model.Provider}' is not valid");

        var mockUser = BuildMockUser(model.MockUser);

        var provider = new FakeAuthProvider(
            providerType,
            model.Name?.Trim(),
            model.Tenant?.Trim(),
            model.ClientId.Trim(),
            model.Callback.Trim(),
            (model.AdditionalCallbacks ?? []).Select(c => c.Trim()).ToList(),
            (model.Scopes ?? []).Select(s => s.Trim()).ToList(),
            mockUser,
            model.AccessTokenLifetimeSeconds ?? DefaultAccessTokenLifetimeSeconds,
            model.CodeLifetimeSeconds ?? DefaultCodeLifetimeSeconds,
            model.SignTokens ?? providerType == AuthProviderType.Msal,
            model.PkceRequired ?? providerType == AuthProviderType.Msal,
            model.Failure?.Trim().ToLowerInvariant(),
            NormalizeFailureStage(model.FailureStage),
            model.ForceExpiredTokens,
            model.TimeoutInMs);

        logger.LogInformation(
            "Adding fake auth provider {provider} {tenant} {clientId}",
            providerType.ToString(), LogSanitizer.Sanitize(provider.Tenant), LogSanitizer.Sanitize(provider.ClientId));

        var id = await providersStore.Add(provider, cancellationToken);
        return Ok(id);
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> DeleteProvider(Guid id, CancellationToken cancellationToken)
    {
        logger.LogInformation("Deleting fake auth provider {id}", id);

        await providersStore.Delete(id, cancellationToken);
        codeStore.PurgeProvider(id);

        return Ok();
    }

    [HttpDelete]
    public async Task<IActionResult> DeleteAllProviders(CancellationToken cancellationToken)
    {
        logger.LogInformation("Purging all fake auth providers");

        await providersStore.DeleteAll(cancellationToken);
        codeStore.PurgeAll();

        return Ok();
    }

    private static MockUserProfile BuildMockUser(MockUserProfileModel? model)
    {
        if (model is null)
            return new MockUserProfile(
                Guid.NewGuid().ToString(),
                DefaultUpn,
                DefaultName,
                Array.Empty<string>(),
                new Dictionary<string, string>());

        return new MockUserProfile(
            string.IsNullOrWhiteSpace(model.ObjectId) ? Guid.NewGuid().ToString() : model.ObjectId.Trim(),
            string.IsNullOrWhiteSpace(model.Upn) ? DefaultUpn : model.Upn.Trim(),
            string.IsNullOrWhiteSpace(model.Name) ? DefaultName : model.Name.Trim(),
            (model.Roles ?? []).Select(r => r.Trim()).ToList(),
            model.ExtraClaims?.ToDictionary(kv => kv.Key.Trim(), kv => kv.Value) ??
                new Dictionary<string, string>());
    }

    private static string NormalizeFailureStage(string? failureStage)
    {
        if (string.IsNullOrWhiteSpace(failureStage))
            return "token";

        var stage = failureStage.Trim().ToLowerInvariant();
        if (!FakeAuthProviderModelValidator.AllowedFailureStages.Contains(stage))
            throw new ValidationException($"FailureStage '{failureStage}' is not valid");

        return stage;
    }
}
