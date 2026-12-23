using Sim.Api.Auth.Models;
using Sim.Api.Validators;

namespace Sim.Api.Auth.Validators;

/// <summary>
/// Validates the fake provider setup model on POST /api/auth.
/// </summary>
public class FakeAuthProviderModelValidator : IValidator<FakeAuthProviderModel>
{
    /// <summary>Error codes that the Failure setting can force.</summary>
    public static readonly string[] AllowedFailures =
    {
        "invalid_request",
        "invalid_client",
        "invalid_scope",
        "unauthorized_client",
        "unsupported_grant_type",
        "invalid_grant",
        "server_error",
        "temporarily_unavailable",
        "consent_required"
    };

    public static readonly string[] AllowedFailureStages = { "authorize", "token" };

    private const int MaxClientIdLength = 200;
    private const int MaxCallbackLength = 2000;
    private const int MaxNameLength = 100;
    private const int MaxTenantLength = 200;
    private const int MaxScopeLength = 500;
    private const int MaxClaimLength = 500;
    private const int MaxScopeCount = 50;
    private const int MaxExtraClaimCount = 50;
    private const int MaxAccessTokenLifetimeSeconds = 86_400;
    private const int MaxCodeLifetimeSeconds = 3_600;

    public async Task Validate(FakeAuthProviderModel model, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(model.Provider))
            throw new ValidationException("Provider is required");

        if (!Enum.TryParse<AuthProviderType>(model.Provider.Trim(), ignoreCase: true, out var providerType))
            throw new ValidationException($"Provider '{model.Provider}' is not valid. Allowed: msal, oauth");

        if (string.IsNullOrWhiteSpace(model.ClientId))
            throw new ValidationException("ClientId is required");

        if (model.ClientId.Trim().Length > MaxClientIdLength || model.ClientId.Any(char.IsControl))
            throw new ValidationException($"ClientId is not valid. Maximum length: {MaxClientIdLength}");

        if (providerType == AuthProviderType.Msal && string.IsNullOrWhiteSpace(model.Tenant))
            throw new ValidationException("Tenant is required for the msal provider");

        if (!string.IsNullOrEmpty(model.Tenant) &&
            (model.Tenant.Trim().Length > MaxTenantLength || model.Tenant.Any(char.IsControl)))
            throw new ValidationException($"Tenant is not valid. Maximum length: {MaxTenantLength}");

        if (!string.IsNullOrEmpty(model.Name) &&
            (model.Name.Trim().Length > MaxNameLength || model.Name.Any(char.IsControl)))
            throw new ValidationException($"Name is not valid. Maximum length: {MaxNameLength}");

        ValidateCallback(model.Callback, "Callback");

        foreach (var additional in model.AdditionalCallbacks ?? [])
            ValidateCallback(additional, "AdditionalCallbacks");

        foreach (var scope in model.Scopes ?? [])
        {
            if (string.IsNullOrWhiteSpace(scope) || scope.Length > MaxScopeLength || scope.Any(char.IsControl))
                throw new ValidationException($"Scope '{scope}' is not valid. Maximum length: {MaxScopeLength}");
        }

        if ((model.Scopes?.Count ?? 0) > MaxScopeCount)
            throw new ValidationException($"Too many scopes. Maximum: {MaxScopeCount}");

        ValidateMockUser(model.MockUser);

        if (model.AccessTokenLifetimeSeconds is < 1 or > MaxAccessTokenLifetimeSeconds)
            throw new ValidationException(
                $"AccessTokenLifetimeSeconds is not valid. Allowed range: 1 to {MaxAccessTokenLifetimeSeconds}");

        if (model.CodeLifetimeSeconds is < 1 or > MaxCodeLifetimeSeconds)
            throw new ValidationException(
                $"CodeLifetimeSeconds is not valid. Allowed range: 1 to {MaxCodeLifetimeSeconds}");

        if (!string.IsNullOrEmpty(model.Failure) &&
            !AllowedFailures.Contains(model.Failure.Trim(), StringComparer.OrdinalIgnoreCase))
            throw new ValidationException(
                $"Failure '{model.Failure}' is not valid. Allowed: {string.Join(", ", AllowedFailures)}");

        if (!string.IsNullOrEmpty(model.FailureStage) &&
            !AllowedFailureStages.Contains(model.FailureStage.Trim(), StringComparer.OrdinalIgnoreCase))
            throw new ValidationException(
                $"FailureStage '{model.FailureStage}' is not valid. Allowed: authorize, token");

        if (model.TimeoutInMs < 0 || model.TimeoutInMs > SimulationsDataEntryModelValidator.MaxTimeoutInMs)
            throw new ValidationException(
                $"TimeoutInMs is not valid: {model.TimeoutInMs}. Allowed range: 0 to {SimulationsDataEntryModelValidator.MaxTimeoutInMs}");

        await Task.CompletedTask;
    }

    private static void ValidateCallback(string? callback, string field)
    {
        if (string.IsNullOrWhiteSpace(callback))
            throw new ValidationException($"{field} is required");

        if (callback.Trim().Length > MaxCallbackLength || callback.Any(char.IsControl))
            throw new ValidationException($"{field} is not valid. Maximum length: {MaxCallbackLength}");

        if (!Uri.TryCreate(callback.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new ValidationException($"{field} must be an absolute http or https URL");

        if (!string.IsNullOrEmpty(uri.UserInfo))
            throw new ValidationException($"{field} must not contain credentials");

        if (!string.IsNullOrEmpty(uri.Fragment))
            throw new ValidationException($"{field} must not contain a fragment");
    }

    private static void ValidateMockUser(MockUserProfileModel? mockUser)
    {
        if (mockUser is null)
            return;

        ValidateOptionalText(mockUser.ObjectId, "MockUser.ObjectId", MaxClaimLength);
        ValidateOptionalText(mockUser.Upn, "MockUser.Upn", MaxClaimLength);
        ValidateOptionalText(mockUser.Name, "MockUser.Name", MaxClaimLength);

        foreach (var role in mockUser.Roles ?? [])
        {
            if (string.IsNullOrWhiteSpace(role) || role.Length > MaxClaimLength || role.Any(char.IsControl))
                throw new ValidationException($"MockUser role '{role}' is not valid");
        }

        var extraClaims = mockUser.ExtraClaims;
        if (extraClaims is null)
            return;

        if (extraClaims.Count > MaxExtraClaimCount)
            throw new ValidationException($"Too many extra claims. Maximum: {MaxExtraClaimCount}");

        foreach (var (key, value) in extraClaims)
        {
            if (string.IsNullOrWhiteSpace(key) || key.Length > MaxClaimLength || key.Any(char.IsControl))
                throw new ValidationException($"MockUser extra claim key '{key}' is not valid");

            if (value is null || value.Length > MaxClaimLength || value.Any(char.IsControl))
                throw new ValidationException($"MockUser extra claim value for '{key}' is not valid");
        }
    }

    private static void ValidateOptionalText(string? value, string field, int maxLength)
    {
        if (value is not null && (value.Length > maxLength || value.Any(char.IsControl)))
            throw new ValidationException($"{field} is not valid. Maximum length: {maxLength}");
    }
}
