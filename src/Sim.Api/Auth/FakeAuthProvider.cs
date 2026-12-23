using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace Sim.Api.Auth;

/// <summary>
/// A registered fake authentication provider.
/// Holds the configuration and an RSA key pair that signs the tokens of this provider.
/// </summary>
public class FakeAuthProvider
{
    public FakeAuthProvider(
        AuthProviderType providerType,
        string? name,
        string? tenant,
        string clientId,
        string callback,
        IReadOnlyList<string> additionalCallbacks,
        IReadOnlyList<string> scopes,
        MockUserProfile mockUser,
        int accessTokenLifetimeSeconds,
        int codeLifetimeSeconds,
        bool signTokens,
        bool pkceRequired,
        string? failure,
        string failureStage,
        bool forceExpiredTokens,
        int timeoutInMs)
    {
        Id = Guid.NewGuid();
        Added = DateTime.UtcNow;
        ProviderType = providerType;
        Name = name;
        Tenant = tenant;
        ClientId = clientId;
        Callback = callback;
        AdditionalCallbacks = additionalCallbacks;
        Scopes = scopes;
        MockUser = mockUser;
        AccessTokenLifetimeSeconds = accessTokenLifetimeSeconds;
        CodeLifetimeSeconds = codeLifetimeSeconds;
        SignTokens = signTokens;
        PkceRequired = pkceRequired;
        Failure = failure;
        FailureStage = failureStage;
        ForceExpiredTokens = forceExpiredTokens;
        TimeoutInMs = timeoutInMs;
        SigningKey = RSA.Create(2048);
        KeyId = TokenSigner.Base64UrlEncode(RandomNumberGenerator.GetBytes(16));
    }

    public Guid Id { get; }
    public DateTime Added { get; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public AuthProviderType ProviderType { get; }
    public string? Name { get; }
    public string? Tenant { get; }
    public string ClientId { get; }
    public string Callback { get; }
    public IReadOnlyList<string> AdditionalCallbacks { get; }
    public IReadOnlyList<string> Scopes { get; }
    public MockUserProfile MockUser { get; }
    public int AccessTokenLifetimeSeconds { get; }
    public int CodeLifetimeSeconds { get; }
    public bool SignTokens { get; }
    public bool PkceRequired { get; }
    public string? Failure { get; }
    public string FailureStage { get; }
    public bool ForceExpiredTokens { get; }
    public int TimeoutInMs { get; }

    /// <summary>
    /// RSA key pair used to sign tokens. Never serialize or log this value.
    /// </summary>
    [JsonIgnore]
    public RSA SigningKey { get; }

    /// <summary>Key id (kid) that identifies the public key in the JWKS document.</summary>
    public string KeyId { get; }
}
