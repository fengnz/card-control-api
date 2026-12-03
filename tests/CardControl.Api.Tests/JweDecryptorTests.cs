using System.Buffers.Text;
using System.Text;
using CardControl.Api.Errors;
using CardControl.Api.Security.Jwe;
using CardControl.Api.Tests.TestSupport;
using Microsoft.AspNetCore.Http;

namespace CardControl.Api.Tests;

/// <summary>
/// Decrypting the partner's JWE (design §4.2). The JWEs are built with jose-jwt, an independent implementation.
/// </summary>
public sealed class JweDecryptorTests : IDisposable
{
    private readonly TestJweKeys _keys = new();
    private readonly JweKeyStore _store;
    private readonly JweDecryptor _decryptor;

    public JweDecryptorTests()
    {
        _store = JweKeyStore.Load(_keys.Settings, AppContext.BaseDirectory);
        _decryptor = new JweDecryptor(_store);
    }

    public void Dispose()
    {
        _store.Dispose();
        _keys.Dispose();
    }

    [Theory]
    [Trait("AC", "JWE-01")]
    [InlineData("4111111111111111")]
    [InlineData("4000056655665556")]
    [InlineData("123456789012")]
    [InlineData("1234567890123456789")]
    public void Decrypts_a_JWE_built_the_way_the_partner_builds_it(string pan)
    {
        var jwe = TestJwe.Encrypt(pan, _keys.PublicKey);

        Assert.Equal(pan, _decryptor.Decrypt(jwe));
    }

    // ---- Failures: the start of JWE-02. The full matrix arrives in step 6. ----

    [Theory]
    [Trait("AC", "JWE-02")]
    [InlineData("")]
    [InlineData("not a jwe")]
    [InlineData("a.b.c")]
    [InlineData("a.b.c.d.e")]
    [InlineData("a.b.c.d.e.f")]
    public void Garbage_is_rejected_as_InvalidEncryptedPan(string garbage)
    {
        AssertInvalidEncryptedPan(() => _decryptor.Decrypt(garbage));
    }

    [Fact]
    [Trait("AC", "JWE-02")]
    public void A_tampered_ciphertext_is_rejected_by_the_authentication_tag()
    {
        var parts = TestJwe.Encrypt("4111111111111111", _keys.PublicKey).Split('.');
        parts[3] = FlipFirstCharacter(parts[3]);

        AssertInvalidEncryptedPan(() => _decryptor.Decrypt(string.Join('.', parts)));
    }

    [Fact]
    [Trait("AC", "JWE-02")]
    public void A_header_that_differs_from_the_encrypted_one_is_rejected()
    {
        // Valid JSON with the same meaning, but not the bytes that were authenticated. The header is the
        // additional authenticated data, so the tag check must fail.
        var parts = TestJwe.Encrypt("4111111111111111", _keys.PublicKey).Split('.');
        var header = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(parts[0]));
        parts[0] = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(" " + header));

        AssertInvalidEncryptedPan(() => _decryptor.Decrypt(string.Join('.', parts)));
    }

    [Fact]
    [Trait("AC", "JWE-02")]
    public void A_JWE_for_an_unknown_key_id_is_rejected()
    {
        var jwe = TestJwe.Encrypt("4111111111111111", _keys.PublicKey, kid: "some-other-key");

        AssertInvalidEncryptedPan(() => _decryptor.Decrypt(jwe));
    }

    [Fact]
    [Trait("AC", "JWE-02")]
    public void Every_failure_gives_the_same_message()
    {
        var parts = TestJwe.Encrypt("4111111111111111", _keys.PublicKey).Split('.');
        var tampered = (string[])parts.Clone();
        tampered[3] = FlipFirstCharacter(tampered[3]);

        var messages = new[]
        {
            Record.Exception(() => _decryptor.Decrypt("garbage"))!.Message,
            Record.Exception(() => _decryptor.Decrypt(string.Join('.', tampered)))!.Message,
            Record.Exception(() => _decryptor.Decrypt(TestJwe.Encrypt("4111111111111111", _keys.PublicKey, "unknown")))!.Message,
        };

        Assert.Single(messages.Distinct());
    }

    private static void AssertInvalidEncryptedPan(Action decrypt)
    {
        var exception = Assert.IsType<ApiException>(Record.Exception(decrypt));
        Assert.Equal(StatusCodes.Status400BadRequest, exception.StatusCode);
        Assert.Equal(ErrorCodes.InvalidEncryptedPan, exception.Code);
    }

    private static string FlipFirstCharacter(string base64Url) => (base64Url[0] == 'A' ? 'B' : 'A') + base64Url[1..];
}
