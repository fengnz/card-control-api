using CardControl.Api.Security.Jwe;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace CardControl.Api.UnitTests;

/// <summary>
/// The bank's JWE key settings are checked when the app starts, and a failure names the setting (design §6). The
/// validator looks for the file; reading the key is the key store's job and is tested with the decryptor.
/// </summary>
public sealed class JweSettingsValidatorTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "card-control-unit-" + Guid.NewGuid().ToString("N"));
    private readonly JweSettingsValidator _validator;

    public JweSettingsValidatorTests()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "key.pem"), "the validator only checks that the file exists");
        _validator = new JweSettingsValidator(new TestEnvironment(_directory));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder is harmless.
        }
    }

    private ValidateOptionsResult Validate(params JweKeySettings[] keys) =>
        _validator.Validate(null, new JweSettings { Keys = [.. keys] });

    private static JweKeySettings Key(string kid, string path = "key.pem") => new() { Kid = kid, PrivateKeyPath = path };

    private static string Failures(ValidateOptionsResult result) => string.Join(" | ", result.Failures ?? []);

    [Fact]
    [Trait("AC", "CFG-03")]
    public void Validate_KeyWithExistingFile_ReturnsSuccess()
    {
        var result = Validate(Key("bank-dev-1"));

        Assert.True(result.Succeeded, Failures(result));
    }

    [Fact]
    [Trait("AC", "CFG-03")]
    public void Validate_RelativeAndAbsolutePath_ReturnsSuccess()
    {
        var result = Validate(Key("relative", "key.pem"), Key("absolute", Path.Combine(_directory, "key.pem")));

        Assert.True(result.Succeeded, Failures(result));
    }

    [Fact]
    [Trait("AC", "CFG-03")]
    public void Validate_NoKey_ReturnsFailure()
    {
        var result = Validate();

        Assert.True(result.Failed);
        Assert.Contains("Jwe:Keys needs at least one key", Failures(result));
    }

    [Theory]
    [Trait("AC", "CFG-03")]
    [InlineData("a")]
    [InlineData("bank-dev-1")]
    [InlineData("Bank.Key_2026-12")]
    public void Validate_KidOfAllowedCharacters_ReturnsSuccess(string kid)
    {
        Assert.True(Validate(Key(kid)).Succeeded);
    }

    [Fact]
    [Trait("AC", "CFG-03")]
    public void Validate_KidOf64Characters_ReturnsSuccess()
    {
        Assert.True(Validate(Key(new string('k', 64))).Succeeded);
    }

    [Theory]
    [Trait("AC", "CFG-03")]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("slash/")]
    [InlineData("quote\"")]
    [InlineData("ünï")]
    [InlineData("kid\n")] // a trailing line break must not slip through a regular expression's '$'
    [InlineData("kid\r\nforged")]
    public void Validate_KidWithDisallowedCharacter_ReturnsFailure(string kid)
    {
        var result = Validate(Key(kid));

        Assert.True(result.Failed);
        Assert.Contains("Jwe:Keys:0:Kid", Failures(result));
    }

    [Fact]
    [Trait("AC", "CFG-03")]
    public void Validate_KidOf65Characters_ReturnsFailure()
    {
        var result = Validate(Key(new string('k', 65)));

        Assert.True(result.Failed);
        Assert.Contains("Jwe:Keys:0:Kid", Failures(result));
    }

    [Fact]
    [Trait("AC", "CFG-03")]
    public void Validate_DuplicateKid_ReturnsFailureNamingTheSecond()
    {
        var result = Validate(Key("bank-1"), Key("Bank-1"), Key("bank-1"));

        Assert.True(result.Failed);
        var failures = Failures(result);
        Assert.Contains("Jwe:Keys:2:Kid 'bank-1' is used more than once", failures);
        Assert.DoesNotContain("Jwe:Keys:1", failures);
    }

    [Theory]
    [Trait("AC", "CFG-03")]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_BlankPath_ReturnsFailure(string path)
    {
        var result = Validate(Key("bank-1", path));

        Assert.True(result.Failed);
        Assert.Contains("Jwe:Keys:0:PrivateKeyPath is required", Failures(result));
    }

    [Fact]
    [Trait("AC", "CFG-03")]
    public void Validate_PathWithNoFile_ReturnsFailureWithPathAndKeygenHint()
    {
        var result = Validate(Key("bank-1", "no-such-key.pem"));

        Assert.True(result.Failed);
        var failures = Failures(result);
        Assert.Contains("Jwe:Keys:0:PrivateKeyPath", failures);
        Assert.Contains(Path.Combine(_directory, "no-such-key.pem"), failures);
        Assert.Contains("keygen", failures);
    }

    [Fact]
    [Trait("AC", "CFG-03")]
    public void Validate_SeveralProblems_ReturnsAllFailures()
    {
        var result = Validate(Key("has space", ""), Key("bank-2", "missing.pem"));

        var failures = Failures(result);
        Assert.Contains("Jwe:Keys:0:Kid", failures);
        Assert.Contains("Jwe:Keys:0:PrivateKeyPath is required", failures);
        Assert.Contains("Jwe:Keys:1:PrivateKeyPath", failures);
    }

    private sealed class TestEnvironment(string contentRootPath) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";

        public string ApplicationName { get; set; } = "CardControl.Api.UnitTests";

        public string ContentRootPath { get; set; } = contentRootPath;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
