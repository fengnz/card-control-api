using CardControl.Api.Security;
using Microsoft.Extensions.Options;

namespace CardControl.Api.UnitTests;

/// <summary>
/// The token validation settings are checked when the app starts, so that wrong ones stop the app instead of
/// failing the first request (design §6, CFG-05).
/// </summary>
public class AuthenticationSettingsValidatorTests
{
    private static readonly AuthenticationSettingsValidator Validator = new();

    private static ValidateOptionsResult Validate(
        string authority = "http://localhost:5090", string audience = "api://card-control", TimeSpan? clockSkew = null) =>
        Validator.Validate(null, new AuthenticationSettings
        {
            Authority = authority,
            Audience = audience,
            ClockSkew = clockSkew ?? TimeSpan.FromSeconds(30),
        });

    private static string Failures(ValidateOptionsResult result) => string.Join(" | ", result.Failures ?? []);

    [Fact]
    [Trait("AC", "CFG-05")]
    public void Validate_DefaultsWithAuthorityAndAudience_ReturnsSuccess()
    {
        var result = Validator.Validate(null, new AuthenticationSettings { Authority = "http://localhost:5090", Audience = "api://card-control" });

        Assert.True(result.Succeeded, Failures(result));
        Assert.Equal(TimeSpan.FromSeconds(30), new AuthenticationSettings().ClockSkew); // design D6, not the framework's 5 minutes
    }

    [Theory]
    [Trait("AC", "CFG-05")]
    [InlineData("http://localhost:5090")]
    [InlineData("https://login.microsoftonline.com/tenant-id/v2.0")]
    public void Validate_AbsoluteHttpOrHttpsAuthority_ReturnsSuccess(string authority)
    {
        Assert.True(Validate(authority: authority).Succeeded);
    }

    [Theory]
    [Trait("AC", "CFG-05")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("idp.example.com")]
    [InlineData("localhost:5090")]
    [InlineData("/relative/path")]
    [InlineData("ftp://idp.example.com")]
    [InlineData("file:///etc/passwd")]
    public void Validate_AuthorityThatIsNotAbsoluteHttpOrHttps_ReturnsFailure(string authority)
    {
        var result = Validate(authority: authority);

        Assert.True(result.Failed);
        Assert.Contains("Authentication:Authority", Failures(result));
    }

    [Theory]
    [Trait("AC", "CFG-05")]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_BlankAudience_ReturnsFailure(string audience)
    {
        var result = Validate(audience: audience);

        Assert.True(result.Failed);
        Assert.Contains("Authentication:Audience", Failures(result));
    }

    [Theory]
    [Trait("AC", "CFG-05")]
    [InlineData(0)]
    [InlineData(30)]
    [InlineData(300)]
    public void Validate_ClockSkewFromZeroToFiveMinutes_ReturnsSuccess(int seconds)
    {
        Assert.True(Validate(clockSkew: TimeSpan.FromSeconds(seconds)).Succeeded);
    }

    [Theory]
    [Trait("AC", "CFG-05")]
    [InlineData(-1)]
    [InlineData(301)]
    [InlineData(3600)]
    public void Validate_ClockSkewOutsideZeroToFiveMinutes_ReturnsFailure(int seconds)
    {
        var result = Validate(clockSkew: TimeSpan.FromSeconds(seconds));

        Assert.True(result.Failed);
        Assert.Contains("Authentication:ClockSkew", Failures(result));
    }

    [Fact]
    [Trait("AC", "CFG-05")]
    public void Validate_SeveralProblems_ReturnsAllFailures()
    {
        var result = Validate(authority: "", audience: "", clockSkew: TimeSpan.FromMinutes(10));

        var failures = Failures(result);
        Assert.Contains("Authentication:Authority", failures);
        Assert.Contains("Authentication:Audience", failures);
        Assert.Contains("Authentication:ClockSkew", failures);
    }
}
