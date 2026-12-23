using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Sim.Api.Auth;

/// <summary>One pending authorization code, created by the authorize endpoint.</summary>
public class AuthCodeRecord
{
    public required string Code { get; init; }
    public required Guid ProviderId { get; init; }
    public required string ClientId { get; init; }
    public string? Tenant { get; init; }
    public required string RedirectUri { get; init; }
    public string? State { get; init; }
    public string? Nonce { get; init; }

    /// <summary>The S256 challenge sent with the authorize request. Null when no PKCE was used.</summary>
    public string? PkceChallenge { get; init; }

    public required MockUserProfile User { get; init; }

    /// <summary>Space-separated scopes granted to this code.</summary>
    public required string Scopes { get; init; }

    public required DateTime ExpiresAtUtc { get; init; }
}

/// <summary>An issued refresh token. Refresh tokens are single use and rotate on exchange.</summary>
public class RefreshTokenRecord
{
    public required string Token { get; init; }
    public required Guid ProviderId { get; init; }
    public required string ClientId { get; init; }
    public string? Tenant { get; init; }
    public required MockUserProfile User { get; init; }
    public required string Scopes { get; init; }
    public required DateTime ExpiresAtUtc { get; init; }
}

/// <summary>An issued opaque (non-JWT) access token, kept so userinfo can resolve it.</summary>
public class IssuedTokenRecord
{
    public required string Token { get; init; }
    public required Guid ProviderId { get; init; }
    public required string ClientId { get; init; }
    public string? Tenant { get; init; }
    public required MockUserProfile User { get; init; }
    public required string Scopes { get; init; }
    public required DateTime ExpiresAtUtc { get; init; }
}

/// <summary>
/// Holds authorization codes, refresh tokens, and opaque access tokens in memory.
/// Codes and refresh tokens are single use. Expired entries are removed lazily on access.
/// Restarting the simulator clears all entries.
/// </summary>
public class AuthorizationCodeStore
{
    private static readonly TimeSpan RefreshTokenLifetime = TimeSpan.FromDays(14);

    private readonly ConcurrentDictionary<string, AuthCodeRecord> _codes = new();
    private readonly ConcurrentDictionary<string, RefreshTokenRecord> _refreshTokens = new();
    private readonly ConcurrentDictionary<string, IssuedTokenRecord> _opaqueTokens = new();

    public AuthCodeRecord IssueCode(
        Guid providerId,
        string clientId,
        string? tenant,
        string redirectUri,
        string? state,
        string? nonce,
        string? pkceChallenge,
        MockUserProfile user,
        string scopes,
        int lifetimeSeconds)
    {
        var record = new AuthCodeRecord
        {
            Code = RandomToken(),
            ProviderId = providerId,
            ClientId = clientId,
            Tenant = tenant,
            RedirectUri = redirectUri,
            State = state,
            Nonce = nonce,
            PkceChallenge = pkceChallenge,
            User = user,
            Scopes = scopes,
            ExpiresAtUtc = DateTime.UtcNow.AddSeconds(lifetimeSeconds)
        };

        _codes[record.Code] = record;
        return record;
    }

    /// <summary>Atomically removes and returns the code. Null when unknown or expired (single use).</summary>
    public AuthCodeRecord? ConsumeCode(string code)
    {
        if (_codes.TryRemove(code, out var record) && record.ExpiresAtUtc > DateTime.UtcNow)
            return record;

        return null;
    }

    public RefreshTokenRecord IssueRefreshToken(
        Guid providerId,
        string clientId,
        string? tenant,
        MockUserProfile user,
        string scopes)
    {
        var record = new RefreshTokenRecord
        {
            Token = RandomToken(),
            ProviderId = providerId,
            ClientId = clientId,
            Tenant = tenant,
            User = user,
            Scopes = scopes,
            ExpiresAtUtc = DateTime.UtcNow.Add(RefreshTokenLifetime)
        };

        _refreshTokens[record.Token] = record;
        return record;
    }

    /// <summary>Atomically removes and returns the refresh token. Null when unknown or expired.</summary>
    public RefreshTokenRecord? ConsumeRefreshToken(string token)
    {
        if (_refreshTokens.TryRemove(token, out var record) && record.ExpiresAtUtc > DateTime.UtcNow)
            return record;

        return null;
    }

    public IssuedTokenRecord IssueOpaqueToken(
        Guid providerId,
        string clientId,
        string? tenant,
        MockUserProfile user,
        string scopes,
        DateTime expiresAtUtc)
    {
        var record = new IssuedTokenRecord
        {
            Token = RandomToken(),
            ProviderId = providerId,
            ClientId = clientId,
            Tenant = tenant,
            User = user,
            Scopes = scopes,
            ExpiresAtUtc = expiresAtUtc
        };

        _opaqueTokens[record.Token] = record;
        return record;
    }

    /// <summary>Returns the opaque token record. Null when unknown or expired. Does not remove.</summary>
    public IssuedTokenRecord? FindOpaqueToken(string token) =>
        _opaqueTokens.TryGetValue(token, out var record) && record.ExpiresAtUtc > DateTime.UtcNow
            ? record
            : null;

    /// <summary>Removes all codes, refresh tokens, and opaque tokens of one provider.</summary>
    public void PurgeProvider(Guid providerId)
    {
        RemoveMatching<AuthCodeRecord>(_codes, r => r.ProviderId == providerId);
        RemoveMatching(_refreshTokens, r => r.ProviderId == providerId);
        RemoveMatching(_opaqueTokens, r => r.ProviderId == providerId);
    }

    public void PurgeAll()
    {
        _codes.Clear();
        _refreshTokens.Clear();
        _opaqueTokens.Clear();
    }

    private static void RemoveMatching<TValue>(ConcurrentDictionary<string, TValue> dictionary, Func<TValue, bool> predicate)
    {
        foreach (var key in dictionary.Keys)
        {
            if (dictionary.TryGetValue(key, out var value) && predicate(value))
                dictionary.TryRemove(key, out _);
        }
    }

    private static string RandomToken() =>
        TokenSigner.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
}
