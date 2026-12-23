namespace Sim.Api.Auth.Models;

/// <summary>
/// Request body for registering a fake provider on POST /api/auth.
/// </summary>
public class FakeAuthProviderModel
{
    /// <summary>"msal" or "oauth" (required).</summary>
    public string Provider { get; set; } = string.Empty;

    /// <summary>Optional label for the provider.</summary>
    public string? Name { get; set; }

    /// <summary>Required for "msal", optional for "oauth".</summary>
    public string? Tenant { get; set; }

    /// <summary>The client id that the authorize and token endpoints validate (required).</summary>
    public string ClientId { get; set; } = string.Empty;

    /// <summary>
    /// The redirect URI of the app under test (required).
    /// The authorize endpoint only redirects to this address.
    /// </summary>
    public string Callback { get; set; } = string.Empty;

    /// <summary>Extra redirect URIs that are also allowed.</summary>
    public List<string>? AdditionalCallbacks { get; set; }

    /// <summary>Allowed scopes. Empty means any scope is accepted.</summary>
    public List<string>? Scopes { get; set; }

    /// <summary>The identity that fake tokens carry.</summary>
    public MockUserProfileModel? MockUser { get; set; }

    /// <summary>Lifetime of access tokens. Default 3600, range 1 to 86400.</summary>
    public int? AccessTokenLifetimeSeconds { get; set; }

    /// <summary>Lifetime of authorization codes. Default 300, range 1 to 3600.</summary>
    public int? CodeLifetimeSeconds { get; set; }

    /// <summary>Default true for "msal", false for "oauth". Controls the access token format.</summary>
    public bool? SignTokens { get; set; }

    /// <summary>Default true for "msal", false for "oauth". Requires PKCE on authorize.</summary>
    public bool? PkceRequired { get; set; }

    /// <summary>Optional forced error code (see the validator for allowed values).</summary>
    public string? Failure { get; set; }

    /// <summary>"authorize" or "token". Default "token". Only used with Failure.</summary>
    public string? FailureStage { get; set; }

    /// <summary>Issues already-expired access tokens, to test refresh logic.</summary>
    public bool ForceExpiredTokens { get; set; }

    /// <summary>Artificial delay in milliseconds on provider endpoints. Range 0 to 30000.</summary>
    public int TimeoutInMs { get; set; }
}

/// <summary>
/// The mock identity inside <see cref="FakeAuthProviderModel"/>.
/// Missing values get safe defaults at registration time.
/// </summary>
public class MockUserProfileModel
{
    public string? ObjectId { get; set; }
    public string? Upn { get; set; }
    public string? Name { get; set; }
    public List<string>? Roles { get; set; }
    public Dictionary<string, string>? ExtraClaims { get; set; }
}
