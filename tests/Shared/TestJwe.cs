using System.Security.Cryptography;
using System.Text;
using Jose;
using AesGcm = System.Security.Cryptography.AesGcm;
using Base64Url = System.Buffers.Text.Base64Url;

namespace CardControl.Api.Tests.Shared;

/// <summary>
/// Plays the partner: encrypts a PAN as a compact JWE (<c>RSA-OAEP-256</c>, <c>A256GCM</c>).
/// </summary>
public static class TestJwe
{
    /// <summary>The protected header of a correct JWE, as jwe-tool writes it.</summary>
    public static string GoodHeader(string kid = TestJweKeys.Kid) =>
        $$"""{"alg":"RSA-OAEP-256","enc":"A256GCM","kid":"{{kid}}"}""";

    /// <summary>
    /// The normal way to make a JWE for a test. Uses jose-jwt, an independent implementation, so the API's own
    /// decryptor isn't only tested against itself (design D2).
    /// </summary>
    public static string Encrypt(string pan, RSA publicKey, string kid = TestJweKeys.Kid) =>
        JWT.Encode(
            pan,
            publicKey,
            JweAlgorithm.RSA_OAEP_256,
            JweEncryption.A256GCM,
            extraHeaders: new Dictionary<string, object> { ["kid"] = kid });

    /// <summary>
    /// Builds a JWE by hand, with the protected header exactly as given, so a test can send a header no library
    /// would write. The content is encrypted and authenticated correctly for that header (the encoded header is the
    /// additional authenticated data), so the only thing wrong with the result is what the test chose to be wrong.
    /// A JWE made by a library and then edited fails the tag check instead, which would let a test for a header rule
    /// pass with the rule removed. Returns the five encoded parts: header, encrypted key, IV, ciphertext, tag.
    /// </summary>
    /// <param name="contentKey">
    /// The key that is wrapped. Defaults to 32 random bytes. A length AES-GCM accepts (16, 24 or 32) also encrypts
    /// the content; any other length is wrapped as it is and the content is encrypted with a key of the right size.
    /// </param>
    public static string[] BuildParts(string headerJson, byte[] plaintext, RSA publicKey, byte[]? contentKey = null)
    {
        contentKey ??= RandomNumberGenerator.GetBytes(32);
        var contentCipherKey = contentKey.Length is 16 or 24 or 32 ? contentKey : RandomNumberGenerator.GetBytes(32);

        var encodedHeader = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(headerJson));
        var iv = RandomNumberGenerator.GetBytes(12);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(contentCipherKey, tag.Length))
            aes.Encrypt(iv, plaintext, ciphertext, tag, Encoding.ASCII.GetBytes(encodedHeader));

        var encryptedKey = publicKey.Encrypt(contentKey, RSAEncryptionPadding.OaepSHA256);

        return
        [
            encodedHeader,
            Base64Url.EncodeToString(encryptedKey),
            Base64Url.EncodeToString(iv),
            Base64Url.EncodeToString(ciphertext),
            Base64Url.EncodeToString(tag),
        ];
    }

    /// <summary><see cref="BuildParts"/> as a compact JWE.</summary>
    public static string EncryptWithHeader(string headerJson, byte[] plaintext, RSA publicKey, byte[]? contentKey = null) =>
        string.Join('.', BuildParts(headerJson, plaintext, publicKey, contentKey));
}
