using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Sim.Api.Auth;

/// <summary>
/// Creates RS256-signed JSON Web Tokens and JWKS documents for fake providers.
/// MSAL client libraries validate the token signature against the published JWKS,
/// so the simulator must sign tokens with a key it also publishes.
/// </summary>
public class TokenSigner
{
    private static readonly JsonSerializerOptions JsonOptions = new();

    /// <summary>
    /// Builds a signed JWT. The payload gets iss, aud, iat, nbf, and exp on top of the given claims.
    /// </summary>
    public string CreateJwt(
        RSA key,
        string keyId,
        string issuer,
        string audience,
        IDictionary<string, object?> claims,
        DateTime notBefore,
        DateTime expires)
    {
        var header = new Dictionary<string, object>
        {
            ["alg"] = "RS256",
            ["typ"] = "JWT",
            ["kid"] = keyId
        };

        var payload = new Dictionary<string, object?>(claims)
        {
            ["iss"] = issuer,
            ["aud"] = audience,
            ["iat"] = ToUnixTime(notBefore),
            ["nbf"] = ToUnixTime(notBefore),
            ["exp"] = ToUnixTime(expires)
        };

        var headerSegment = Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(header, JsonOptions));
        var payloadSegment = Base64UrlEncode(JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions));
        var signingInput = Encoding.ASCII.GetBytes($"{headerSegment}.{payloadSegment}");

        var signature = key.SignData(signingInput, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        return $"{headerSegment}.{payloadSegment}.{Base64UrlEncode(signature)}";
    }

    /// <summary>Builds one JWK (public key) entry for the JWKS document.</summary>
    public IDictionary<string, object> BuildJwk(RSA key, string keyId)
    {
        var parameters = key.ExportParameters(false);
        return new Dictionary<string, object>
        {
            ["kty"] = "RSA",
            ["use"] = "sig",
            ["alg"] = "RS256",
            ["kid"] = keyId,
            ["n"] = Base64UrlEncode(parameters.Modulus ?? Array.Empty<byte>()),
            ["e"] = Base64UrlEncode(parameters.Exponent ?? Array.Empty<byte>())
        };
    }

    /// <summary>Computes the S256 PKCE challenge: base64url(sha256(verifier)).</summary>
    public static string ComputeS256Challenge(string verifier) =>
        Base64UrlEncode(SHA256.HashData(Encoding.UTF8.GetBytes(verifier)));

    public static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');

    public static byte[] Base64UrlDecode(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        switch (padded.Length % 4)
        {
            case 2:
                padded += "==";
                break;
            case 3:
                padded += "=";
                break;
        }

        return Convert.FromBase64String(padded);
    }

    private static long ToUnixTime(DateTime value) =>
        new DateTimeOffset(value.ToUniversalTime(), TimeSpan.Zero).ToUnixTimeSeconds();
}
