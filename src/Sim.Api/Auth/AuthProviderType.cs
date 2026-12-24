namespace Sim.Api.Auth;

/// <summary>
/// The kind of authentication provider that Sim.Api fakes.
/// </summary>
public enum AuthProviderType
{
    /// <summary>Microsoft identity platform (MSAL) style provider.</summary>
    Msal,

    /// <summary>Generic OAuth 2.0 provider.</summary>
    OAuth
}
