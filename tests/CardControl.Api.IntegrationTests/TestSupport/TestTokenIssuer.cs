using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace CardControl.Api.IntegrationTests.TestSupport;

/// <summary>
/// What a test token contains. The defaults match a token the mock identity provider issues to
/// <c>partner-app</c>; each test changes only what it is about.
/// </summary>
public sealed record TokenSpec
{
    public string Issuer { get; init; } = TestTokenIssuer.Issuer;

    public string Audience { get; init; } = TestTokenIssuer.Audience;

    /// <summary>The <c>azp</c> claim. <c>null</c> leaves it out.</summary>
    public string? AuthorizedParty { get; init; } = "partner-app";

    /// <summary>The <c>roles</c> claim. <c>null</c> leaves it out, as the identity provider does for a client with no roles.</summary>
    public string[]? Roles { get; init; } = ["CardControl.Write"];

    /// <summary>How long from now the token expires. Negative means it has already expired.</summary>
    public TimeSpan ExpiresIn { get; init; } = TimeSpan.FromHours(1);

    /// <summary>Signs with something other than the trusted key and RS256.</summary>
    public SigningCredentials? Credentials { get; init; }
}

/// <summary>
/// Issues access tokens signed with a test RSA key, shaped like the mock identity provider's tokens (starter README).
/// Expired tokens are signed with past times, so tests never wait.
/// </summary>
public sealed class TestTokenIssuer
{
    public const string Issuer = "http://localhost:5090";
    public const string Audience = "api://card-control";
    public const string KeyId = "test-key-1";

    /// <summary>The key the API is told to trust.</summary>
    public RsaSecurityKey SigningKey { get; } = CreateKey(KeyId);

    public static RsaSecurityKey CreateKey(string keyId) => new(RSA.Create(2048)) { KeyId = keyId };

    public string Create(TokenSpec? spec = null)
    {
        spec ??= new TokenSpec();

        var now = DateTime.UtcNow;
        var expires = now.Add(spec.ExpiresIn);
        // Like the identity provider: an already-expired token was issued an hour before it expired.
        var issuedAt = spec.ExpiresIn > TimeSpan.Zero ? now : expires.AddHours(-1);

        var claims = new Dictionary<string, object>
        {
            ["sub"] = "3b8f2c6e-9a1d-4f7b-8e2c-5d6a7b8c9d01",
            ["azpacr"] = "1",
            ["tid"] = "7d2e4c1a-5b3f-4e8a-9c6d-1f0a2b3c4d5e",
            ["jti"] = Guid.NewGuid().ToString(),
            ["ver"] = "2.0",
        };
        if (spec.AuthorizedParty is not null)
            claims["azp"] = spec.AuthorizedParty;
        if (spec.Roles is not null)
            claims["roles"] = spec.Roles;

        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = spec.Issuer,
            Audience = spec.Audience,
            IssuedAt = issuedAt,
            NotBefore = issuedAt,
            Expires = expires,
            Claims = claims,
            SigningCredentials = spec.Credentials ?? new SigningCredentials(SigningKey, SecurityAlgorithms.RsaSha256),
        });
    }

    /// <summary>A token with <c>alg: none</c> and no signature, built from the payload of a normal token.</summary>
    public string CreateUnsigned(TokenSpec? spec = null)
    {
        var payload = Create(spec).Split('.')[1];
        var header = Base64UrlEncoder.Encode(Encoding.UTF8.GetBytes("""{"alg":"none","typ":"JWT"}"""));
        return $"{header}.{payload}.";
    }
}
