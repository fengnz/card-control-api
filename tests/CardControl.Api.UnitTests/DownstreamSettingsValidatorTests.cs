using CardControl.Api.Downstream;
using Microsoft.Extensions.Options;

namespace CardControl.Api.UnitTests;

/// <summary>
/// A downstream base URL has to be an absolute http(s) URL that ends with "/", because without the slash combining
/// it with a request path silently drops the last path segment (design §6, CFG-02). Both services follow the same
/// rule, so each case names the one it runs for.
/// </summary>
public class DownstreamSettingsValidatorTests
{
    private static readonly DownstreamSettingsValidator Validator = new();

    private static ValidateOptionsResult Validate(string service, string baseUrl) =>
        service == "tokenisation"
            ? Validator.Validate(null, new TokenisationSettings { BaseUrl = baseUrl })
            : Validator.Validate(null, new CardPlatformSettings { BaseUrl = baseUrl });

    private static string Failures(ValidateOptionsResult result) => string.Join(" | ", result.Failures ?? []);

    [Theory]
    [Trait("AC", "CFG-02")]
    [InlineData("tokenisation", "http://localhost:5070/")]
    [InlineData("tokenisation", "https://tokenisation.example.com/")]
    [InlineData("tokenisation", "http://localhost:5070/gateway/tokenisation/")] // a gateway prefix is kept
    [InlineData("card platform", "http://localhost:5080/")]
    [InlineData("card platform", "https://card-platform.example.com/v2/")]
    public void Validate_AbsoluteHttpUrlEndingWithSlash_ReturnsSuccess(string service, string baseUrl)
    {
        var result = Validate(service, baseUrl);

        Assert.True(result.Succeeded, Failures(result));
    }

    [Theory]
    [Trait("AC", "CFG-02")]
    [InlineData("tokenisation", "Tokenisation:BaseUrl", "")]
    [InlineData("tokenisation", "Tokenisation:BaseUrl", "   ")]
    [InlineData("tokenisation", "Tokenisation:BaseUrl", "http://localhost:5070")] // no trailing slash
    [InlineData("tokenisation", "Tokenisation:BaseUrl", "http://localhost:5070/tokenisation")] // no trailing slash, with a path
    [InlineData("tokenisation", "Tokenisation:BaseUrl", "ftp://localhost:5070/")]
    [InlineData("tokenisation", "Tokenisation:BaseUrl", "localhost:5070/")]
    [InlineData("tokenisation", "Tokenisation:BaseUrl", "/relative/")]
    [InlineData("card platform", "CardPlatform:BaseUrl", "")]
    [InlineData("card platform", "CardPlatform:BaseUrl", "http://localhost:5080")]
    [InlineData("card platform", "CardPlatform:BaseUrl", "http://localhost:5080/cards-platform")]
    [InlineData("card platform", "CardPlatform:BaseUrl", "file:///var/cards/")]
    [InlineData("card platform", "CardPlatform:BaseUrl", "localhost:5080/")]
    [InlineData("card platform", "CardPlatform:BaseUrl", "/relative/")]
    public void Validate_BlankRelativeNonHttpOrNoTrailingSlash_ReturnsFailure(string service, string setting, string baseUrl)
    {
        var result = Validate(service, baseUrl);

        Assert.True(result.Failed);
        Assert.Contains(setting, Failures(result));
    }

    [Fact]
    [Trait("AC", "CFG-02")]
    public void Validate_MissingTrailingSlash_ReturnsFailureThatExplainsWhy()
    {
        var result = Validate("card platform", "http://localhost:5080");

        Assert.Contains("part of its path is dropped", Failures(result));
    }

    [Fact]
    [Trait("AC", "CFG-02")]
    public void Uri_BaseWithAndWithoutTrailingSlash_KeepsOrDropsLastSegment()
    {
        // Why the validator insists on the slash: with it a request path is added to the base path, without it the
        // last segment of the base path is replaced.
        Assert.Equal(
            "http://localhost:5070/gateway/tokenisation/tokens",
            new Uri(new Uri("http://localhost:5070/gateway/tokenisation/"), "tokens").ToString());
        Assert.Equal(
            "http://localhost:5070/gateway/tokens",
            new Uri(new Uri("http://localhost:5070/gateway/tokenisation"), "tokens").ToString());
    }
}
