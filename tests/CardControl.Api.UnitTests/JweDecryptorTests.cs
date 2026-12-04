using System.Security.Cryptography;
using System.Text;
using CardControl.Api.Cards;
using CardControl.Api.Errors;
using CardControl.Api.Security.Jwe;
using Microsoft.AspNetCore.Http;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Base64Url = System.Buffers.Text.Base64Url;

namespace CardControl.Api.UnitTests;

/// <summary>
/// Decrypting the partner's JWE (design §4.2). A good JWE is built with jose-jwt, an independent implementation. The
/// wrong ones come from <see cref="BadJwe"/>, which builds each by hand with a correct tag, so that only the rule under
/// test can refuse it (design D21).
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
    public void Decrypt_JweBuiltByPartner_ReturnsPan(string pan)
    {
        var jwe = TestJwe.Encrypt(pan, _keys.PublicKey);

        Assert.Equal(new Pan(pan), _decryptor.Decrypt(jwe));
    }

    [Fact]
    [Trait("AC", "JWE-02")]
    public void Decrypt_HandBuiltJweWithAGoodHeader_ReturnsPan()
    {
        // The control for the matrix below: the hand-built JWEs are made the way this one is, so a rejection can
        // only come from what a test changed.
        var jwe = TestJwe.EncryptWithHeader(TestJwe.GoodHeader(), Encoding.ASCII.GetBytes(BadJwe.Pan), _keys.PublicKey);

        Assert.Equal(new Pan(BadJwe.Pan), _decryptor.Decrypt(jwe));
    }

    // ---- JWE-02: every way a JWE can be wrong (the kinds are listed in BadJwe) ----

    public static TheoryData<string> BadKinds => BadJwe.KindData();

    [Theory]
    [Trait("AC", "JWE-02")]
    [MemberData(nameof(BadKinds))]
    public void Decrypt_BadJwe_ThrowsInvalidEncryptedPan(string kind)
    {
        var jwe = BadJwe.Create(kind, _keys.PublicKey);

        var exception = AssertInvalidEncryptedPan(() => _decryptor.Decrypt(jwe));

        Assert.Null(exception.InnerException);
    }

    [Fact]
    [Trait("AC", "JWE-02")]
    public void Decrypt_EveryKindOfBadJwe_GivesTheSameMessageAndDetail()
    {
        var failures = BadJwe.Kinds
            .Select(kind => Assert.IsType<ApiException>(Record.Exception(() => _decryptor.Decrypt(BadJwe.Create(kind, _keys.PublicKey)))))
            .ToList();

        Assert.NotEmpty(failures);
        Assert.Single(failures.Select(f => (f.Message, f.Detail, f.StatusCode, f.Code, f.IsRejection)).Distinct());
        Assert.All(failures, f => Assert.Null(f.Detail));
    }

    [Theory]
    [Trait("AC", "JWE-02")]
    [InlineData("")]
    [InlineData("not a jwe")]
    [InlineData("a.b.c")]
    [InlineData("a.b.c.d.e")]
    [InlineData("a.b.c.d.e.f")]
    public void Decrypt_Garbage_ThrowsInvalidEncryptedPan(string garbage)
    {
        AssertInvalidEncryptedPan(() => _decryptor.Decrypt(garbage));
    }

    // ---- JWE-03: what comes out is judged by PanFormat, so bytes that aren't text still decrypt ----

    public static TheoryData<string> PlaintextsThatAreNotUtf8 => new()
    {
        "a UTF-16 number with a byte order mark",
        "a lone continuation byte",
        "a truncated multi-byte character",
    };

    [Theory]
    [Trait("AC", "JWE-03")]
    [MemberData(nameof(PlaintextsThatAreNotUtf8))]
    public void Decrypt_PlaintextThatIsNotUtf8_ReturnsTextThatIsNotAPan(string scenario)
    {
        byte[] plaintext = scenario switch
        {
            "a UTF-16 number with a byte order mark" => [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(BadJwe.Pan)],
            "a lone continuation byte" => [.. Encoding.ASCII.GetBytes("411111111111111"), 0x80],
            "a truncated multi-byte character" => [.. Encoding.ASCII.GetBytes("411111111111111"), 0xE2, 0x82],
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Unknown test scenario."),
        };
        var jwe = TestJwe.EncryptWithHeader(TestJwe.GoodHeader(), plaintext, _keys.PublicKey);

        var decrypted = _decryptor.Decrypt(jwe);

        // Authenticated bytes that aren't a card number are the partner's mistake, not a bad JWE (design D22).
        Assert.False(decrypted.IsValid());
    }

    [Fact]
    [Trait("AC", "JWE-03")]
    public void Decrypt_EmptyPlaintext_ReturnsEmptyText()
    {
        var jwe = TestJwe.EncryptWithHeader(TestJwe.GoodHeader(), [], _keys.PublicKey);

        Assert.Equal(new Pan(""), _decryptor.Decrypt(jwe));
    }

    [Fact]
    [Trait("AC", "JWE-03")]
    public void Decrypt_DigitsWithSpaces_ReturnsThemUntouched()
    {
        // Nothing is cleaned up on the way: PanFormat refuses the spaces, so the partner is told.
        var jwe = TestJwe.Encrypt("4111 1111 1111 1111", _keys.PublicKey);

        Assert.Equal(new Pan("4111 1111 1111 1111"), _decryptor.Decrypt(jwe));
    }

    // ---- With a substitute for the key store: the decryptor's own steps, without an RSA key (design D24) ----

    private static IJweKeyStore StoreWith(IJweKey key)
    {
        var store = Substitute.For<IJweKeyStore>();
        store.TryGetKey(TestJweKeys.Kid, out Arg.Any<IJweKey?>()).Returns(call =>
        {
            call[1] = key;
            return true;
        });
        return store;
    }

    [Fact]
    [Trait("AC", "JWE-02")]
    public void Decrypt_KidTheStoreDoesNotHave_IsInvalidEncryptedPanAndNoKeyIsAskedForAnythingElse()
    {
        var store = Substitute.For<IJweKeyStore>(); // a substitute finds no key
        var jwe = TestJwe.Encrypt("4111111111111111", _keys.PublicKey, kid: "some-other-key");

        AssertInvalidEncryptedPan(() => new JweDecryptor(store).Decrypt(jwe));

        store.Received(1).TryGetKey("some-other-key", out Arg.Any<IJweKey?>());
    }

    [Fact]
    [Trait("AC", "JWE-02")]
    public void Decrypt_KeyThatCantUnwrapTheContentKey_IsInvalidEncryptedPanWithNothingOfTheCause()
    {
        var key = Substitute.For<IJweKey>();
        key.UnwrapContentKey(Arg.Any<byte[]>()).Throws(new CryptographicException("the private key said something"));
        var jwe = TestJwe.Encrypt("4111111111111111", _keys.PublicKey);

        var error = AssertInvalidEncryptedPan(() => new JweDecryptor(StoreWith(key)).Decrypt(jwe));

        Assert.Null(error.InnerException);
        Assert.DoesNotContain("private key", error.Message);
    }

    [Fact]
    [Trait("AC", "JWE-01")]
    public void Decrypt_KeyThatUnwrapsTheContentKey_IsGivenTheEncryptedKeyPartAsSentAndTheJweDecrypts()
    {
        var contentKey = RandomNumberGenerator.GetBytes(32);
        var parts = TestJwe.BuildParts(TestJwe.GoodHeader(), Encoding.ASCII.GetBytes("4111111111111111"), _keys.PublicKey, contentKey);
        var key = Substitute.For<IJweKey>();
        // A copy: the decryptor wipes the key it is given as soon as it has used it.
        key.UnwrapContentKey(Arg.Any<byte[]>()).Returns(_ => (byte[])contentKey.Clone());

        var pan = new JweDecryptor(StoreWith(key)).Decrypt(string.Join('.', parts));

        Assert.Equal(new Pan("4111111111111111"), pan);
        var encryptedKey = Base64Url.DecodeFromChars(parts[1]);
        key.Received(1).UnwrapContentKey(Arg.Is<byte[]>(received => received.SequenceEqual(encryptedKey)));
    }

    private static ApiException AssertInvalidEncryptedPan(Action decrypt)
    {
        var exception = Assert.IsType<ApiException>(Record.Exception(decrypt));
        Assert.Equal(StatusCodes.Status400BadRequest, exception.StatusCode);
        Assert.Equal(ErrorCodes.InvalidEncryptedPan, exception.Code);
        Assert.True(exception.IsRejection);
        return exception;
    }
}
