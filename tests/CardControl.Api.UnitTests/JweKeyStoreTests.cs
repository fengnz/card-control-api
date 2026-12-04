using System.Security.Cryptography;
using CardControl.Api.Security.Jwe;

namespace CardControl.Api.UnitTests;

/// <summary>
/// Loading the bank's private keys at startup (design §4.2, CFG-03): a key that can't be used stops the app, the
/// message names the setting and never holds key material, and a key is found by its <c>kid</c>.
/// </summary>
public sealed class JweKeyStoreTests : IDisposable
{
    private readonly TestJweKeys _good = new();
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "card-control-keystore-tests-" + Guid.NewGuid().ToString("N"));

    public JweKeyStoreTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        _good.Dispose();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder is harmless.
        }
    }

    private string WriteFile(string name, string content)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, content);
        return path;
    }

    private string WriteKey(string name, int bits)
    {
        using var rsa = RSA.Create(bits);
        return WriteFile(name, rsa.ExportPkcs8PrivateKeyPem());
    }

    private static JweSettings Settings(params (string Kid, string Path)[] keys) =>
        new() { Keys = [.. keys.Select(k => new JweKeySettings { Kid = k.Kid, PrivateKeyPath = k.Path })] };

    private static InvalidOperationException LoadFails(JweSettings settings) =>
        Assert.IsType<InvalidOperationException>(Record.Exception(() => JweKeyStore.Load(settings, AppContext.BaseDirectory)));

    // ---- A key that works ----

    [Fact]
    [Trait("AC", "JWE-01")]
    public void TryGetKey_ConfiguredKid_ReturnsAKeyThatUnwrapsAContentKeyEncryptedForIt()
    {
        using var store = JweKeyStore.Load(_good.Settings, AppContext.BaseDirectory);
        var contentKey = RandomNumberGenerator.GetBytes(32);
        var wrapped = _good.PublicKey.Encrypt(contentKey, RSAEncryptionPadding.OaepSHA256);

        Assert.True(store.TryGetKey(TestJweKeys.Kid, out var key));

        Assert.Equal(contentKey, key.UnwrapContentKey(wrapped));
    }

    [Theory]
    [Trait("AC", "JWE-02")]
    [InlineData("some-other-key")]
    [InlineData("BANK-TEST-1")] // a kid is compared exactly
    [InlineData("")]
    public void TryGetKey_KidThatIsNotConfigured_ReturnsFalse(string kid)
    {
        using var store = JweKeyStore.Load(_good.Settings, AppContext.BaseDirectory);

        Assert.False(store.TryGetKey(kid, out var key));
        Assert.Null(key);
    }

    [Fact]
    [Trait("AC", "JWE-01")]
    public void TryGetKey_TwoConfiguredKeys_FindsEachByItsOwnKid()
    {
        var second = WriteKey("second.pem", 2048);
        using var store = JweKeyStore.Load(
            Settings((TestJweKeys.Kid, _good.PrivateKeyPath), ("bank-test-2", second)), AppContext.BaseDirectory);

        Assert.True(store.TryGetKey(TestJweKeys.Kid, out var first));
        Assert.True(store.TryGetKey("bank-test-2", out var other));
        Assert.NotSame(first, other);
    }

    [Theory]
    [InlineData("keys/bank.pem")]
    [InlineData("../keys/bank.pem")]
    public void ResolvePath_RelativePath_IsResolvedAgainstTheContentRoot(string relative)
    {
        var root = Path.Combine(Path.GetTempPath(), "content-root", "app");

        Assert.Equal(Path.GetFullPath(Path.Combine(root, relative)), JweKeyStore.ResolvePath(relative, root));
    }

    [Fact]
    public void ResolvePath_AbsolutePath_IsLeftAlone()
    {
        Assert.Equal(_good.PrivateKeyPath, JweKeyStore.ResolvePath(_good.PrivateKeyPath, "/some/other/root"));
    }

    // ---- A key that doesn't ----

    [Fact]
    [Trait("AC", "CFG-03")]
    public void Load_KeyUnder2048Bits_ThrowsNamingTheSettingAndTheMinimum()
    {
        var weak = WriteKey("weak.pem", 1024);

        var failure = LoadFails(Settings(("weak-1", weak)));

        Assert.Equal("Jwe:Keys:0:PrivateKeyPath: the RSA key must be at least 2048 bits.", failure.Message);
    }

    [Fact]
    [Trait("AC", "CFG-03")]
    public void Load_Key2048Bits_IsAccepted()
    {
        var exactly = WriteKey("exactly.pem", 2048);

        using var store = JweKeyStore.Load(Settings(("bank-1", exactly)), AppContext.BaseDirectory);

        Assert.True(store.TryGetKey("bank-1", out _));
    }

    [Fact]
    [Trait("AC", "CFG-03")]
    public void Load_FileThatIsNotAPrivateKey_ThrowsNamingTheSettingAndNothingOfTheFile()
    {
        var path = WriteFile("notakey.pem", "-----BEGIN PRIVATE KEY-----\nmarker-that-must-not-be-echoed\n-----END PRIVATE KEY-----\n");

        var failure = LoadFails(Settings(("bank-1", path)));

        Assert.Equal("Jwe:Keys:0:PrivateKeyPath: the file is not a usable PKCS#8 RSA private key.", failure.Message);
        Assert.DoesNotContain("marker-that-must-not-be-echoed", failure.Message);
    }

    [Fact]
    [Trait("AC", "CFG-03")]
    public void Load_PublicKeyInsteadOfAPrivateOne_ThrowsNamingTheSetting()
    {
        var path = WriteFile("public.pem", _good.PublicKey.ExportSubjectPublicKeyInfoPem());

        var failure = LoadFails(Settings(("bank-1", path)));

        // ImportFromPem accepts a public key, so without the check at load this would start, and every JWE would then fail.
        Assert.Equal("Jwe:Keys:0:PrivateKeyPath: the file is not a usable PKCS#8 RSA private key.", failure.Message);
    }

    [Fact]
    [Trait("AC", "CFG-03")]
    public void Load_MissingFile_ThrowsNamingTheSettingAndNotThePath()
    {
        var failure = LoadFails(Settings(("bank-1", Path.Combine(_directory, "not-there.pem"))));

        Assert.StartsWith("Jwe:Keys:0:PrivateKeyPath:", failure.Message);
        Assert.DoesNotContain(_directory, failure.Message);
    }

    [Fact]
    [Trait("AC", "CFG-03")]
    public void Load_SecondKeyUnusable_NamesTheSecondSettingAndLoadsNothing()
    {
        var weak = WriteKey("weak.pem", 1024);

        var failure = LoadFails(Settings((TestJweKeys.Kid, _good.PrivateKeyPath), ("weak-1", weak)));

        Assert.StartsWith("Jwe:Keys:1:PrivateKeyPath:", failure.Message);
    }
}
