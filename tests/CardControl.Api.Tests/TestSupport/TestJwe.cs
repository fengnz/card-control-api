using System.Security.Cryptography;
using Jose;

namespace CardControl.Api.Tests.TestSupport;

/// <summary>
/// Plays the partner: encrypts a PAN as a compact JWE (<c>RSA-OAEP-256</c>, <c>A256GCM</c>). Uses jose-jwt, an
/// independent implementation, so the API's own decryptor isn't only tested against itself (design D2).
/// </summary>
public static class TestJwe
{
    public static string Encrypt(string pan, RSA publicKey, string kid = TestJweKeys.Kid) =>
        JWT.Encode(
            pan,
            publicKey,
            JweAlgorithm.RSA_OAEP_256,
            JweEncryption.A256GCM,
            extraHeaders: new Dictionary<string, object> { ["kid"] = kid });
}
