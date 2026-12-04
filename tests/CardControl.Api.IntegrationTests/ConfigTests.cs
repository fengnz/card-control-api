using System.Net;
using CardControl.Api.IntegrationTests.TestSupport;

namespace CardControl.Api.IntegrationTests;

/// <summary>
/// Bad configuration must stop the app at startup, with a message that names the setting, instead of failing
/// the first request (design §6).
/// </summary>
public class ConfigTests
{
    [Fact]
    [Trait("AC", "CFG-03")]
    public void Startup_fails_when_the_private_key_file_is_missing()
    {
        using var factory = new ApiFactory(new Dictionary<string, string?>
        {
            ["Jwe:Keys:0:PrivateKeyPath"] = Path.Combine(Path.GetTempPath(), "card-control-no-such-key.pem"),
        });

        var message = StartupFailureMessage(factory);

        Assert.Contains("Jwe:Keys:0:PrivateKeyPath", message);
    }

    [Fact]
    [Trait("AC", "CFG-03")]
    public void Startup_fails_when_the_private_key_file_is_not_a_key()
    {
        var notAKey = Path.Combine(Path.GetTempPath(), $"card-control-not-a-key-{Guid.NewGuid():N}.pem");
        File.WriteAllText(notAKey, "this is not a PEM file");
        try
        {
            using var factory = new ApiFactory(new Dictionary<string, string?> { ["Jwe:Keys:0:PrivateKeyPath"] = notAKey });

            var message = StartupFailureMessage(factory);

            Assert.Contains("Jwe:Keys:0:PrivateKeyPath", message);
        }
        finally
        {
            File.Delete(notAKey);
        }
    }

    // ---- CFG-02: downstream base URLs ----

    [Theory]
    [Trait("AC", "CFG-02")]
    [InlineData("Tokenisation:BaseUrl", "")]
    [InlineData("Tokenisation:BaseUrl", "   ")]
    [InlineData("Tokenisation:BaseUrl", "http://localhost:5070")] // no trailing slash
    [InlineData("Tokenisation:BaseUrl", "http://localhost:5070/tokenisation")] // no trailing slash, with a path
    [InlineData("Tokenisation:BaseUrl", "ftp://localhost:5070/")]
    [InlineData("CardPlatform:BaseUrl", "")]
    [InlineData("CardPlatform:BaseUrl", "http://localhost:5080")] // no trailing slash
    [InlineData("CardPlatform:BaseUrl", "localhost:5080/")] // not an http(s) URL
    [InlineData("CardPlatform:BaseUrl", "/relative/")]
    public void Startup_fails_when_a_downstream_base_url_is_missing_or_malformed(string setting, string value)
    {
        using var factory = new ApiFactory(new Dictionary<string, string?> { [setting] = value });

        var message = StartupFailureMessage(factory);

        Assert.Contains(setting, message);
    }

    // ---- CFG-06: timeouts, the request budget and the retry delay ----

    [Theory]
    [Trait("AC", "CFG-06")]
    [InlineData("Tokenisation:Timeout", "00:00:00")]
    [InlineData("Tokenisation:Timeout", "00:05:00")]
    [InlineData("CardPlatform:Timeout", "-00:00:01")]
    [InlineData("Downstream:RequestBudget", "00:00:00")]
    [InlineData("Downstream:RetryDelay", "00:01:00")]
    [InlineData("Downstream:RetryDelay", "-00:00:01")]
    public void Startup_fails_when_a_downstream_timeout_budget_or_retry_delay_is_out_of_range(string setting, string value)
    {
        using var factory = new ApiFactory(new Dictionary<string, string?> { [setting] = value });

        var message = StartupFailureMessage(factory);

        Assert.Contains(setting, message);
    }

    /// <summary>
    /// The reason for the trailing-slash rule: a base URL with a path keeps it when a request path is added, so the
    /// API can sit behind a gateway prefix.
    /// </summary>
    [Fact]
    [Trait("AC", "CFG-02")]
    public async Task Base_url_path_is_kept_when_requests_are_sent()
    {
        using var factory = new ApiFactory(new Dictionary<string, string?>
        {
            ["Tokenisation:BaseUrl"] = "http://localhost:5070/gateway/tokenisation/",
            ["CardPlatform:BaseUrl"] = "http://localhost:5080/gateway/cards-platform/",
        });
        factory.Downstream.Respond = request => request.RequestUri!.AbsolutePath.EndsWith("/tokens", StringComparison.Ordinal)
            ? FakeDownstream.TokenResponse()
            : FakeDownstream.CardResponse("Locked");

        using var response = await factory.SendAsync(factory.RequestFor(TestPans.CorporateOneActive));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            [
                "/gateway/tokenisation/tokens",
                $"/gateway/cards-platform/cards/{FakeDownstream.CardToken}",
                $"/gateway/cards-platform/cards/{FakeDownstream.CardToken}/lock",
            ],
            factory.Downstream.Requests.Select(r => r.Path));
    }

    // ---- CFG-04: partners ----

    [Fact]
    [Trait("AC", "CFG-04")]
    public void Startup_fails_when_no_partner_is_configured()
    {
        // Production has no committed partners, so a deployment that forgets them must not start.
        using var factory = new ApiFactory(ProductionSettings.Create(withPartners: false)) { EnvironmentName = "Production" };

        var message = StartupFailureMessage(factory);

        Assert.Contains("Partners needs at least one partner", message);
    }

    [Theory]
    [Trait("AC", "CFG-04")]
    [InlineData("Partners:0:ClientId", "", "Partners:0:ClientId")]
    [InlineData("Partners:0:ClientId", "   ", "Partners:0:ClientId")]
    [InlineData("Partners:0:AllowedCorporates:1", "", "Partners:0:AllowedCorporates:1")]
    [InlineData("Partners:0:AllowedCorporates:1", "CORP-1001", "Partners:0:AllowedCorporates:1")] // listed twice
    [InlineData("Partners:0:AllowedCorporates:1", "CORP\u0007", "Partners:0:AllowedCorporates:1")]
    public void Startup_fails_when_a_partner_or_corporate_is_malformed(string setting, string value, string expectedInMessage)
    {
        using var factory = new ApiFactory(new Dictionary<string, string?> { [setting] = value });

        var message = StartupFailureMessage(factory);

        Assert.Contains(expectedInMessage, message);
    }

    [Fact]
    [Trait("AC", "CFG-04")]
    public void Startup_fails_when_a_corporate_id_is_longer_than_a_request_may_carry()
    {
        using var factory = new ApiFactory(new Dictionary<string, string?> { ["Partners:0:AllowedCorporates:1"] = new string('C', 65) });

        var message = StartupFailureMessage(factory);

        Assert.Contains("Partners:0:AllowedCorporates:1", message);
    }

    [Fact]
    [Trait("AC", "CFG-04")]
    public void Startup_fails_when_two_partners_share_a_client_id()
    {
        using var factory = new ApiFactory(new Dictionary<string, string?>
        {
            ["Partners:1:ClientId"] = "partner-app",
            ["Partners:1:AllowedCorporates:0"] = "CORP-1001",
        });

        var message = StartupFailureMessage(factory);

        Assert.Contains("Partners:1:ClientId 'partner-app' is used more than once", message);
    }

    [Fact]
    [Trait("AC", "CFG-04")]
    public void Startup_fails_when_a_partner_has_no_corporates()
    {
        using var factory = new ApiFactory(new Dictionary<string, string?> { ["Partners:1:ClientId"] = "second-partner" });

        var message = StartupFailureMessage(factory);

        Assert.Contains("Partners:1:AllowedCorporates needs at least one corporate", message);
    }

    /// <summary>Starts the host, expects it to fail, and returns the messages of the whole exception chain.</summary>
    private static string StartupFailureMessage(ApiFactory factory)
    {
        var failure = Record.Exception(() => factory.CreateClient());

        Assert.NotNull(failure);

        var messages = new List<string>();
        for (var exception = failure; exception is not null; exception = exception.InnerException)
            messages.Add(exception.Message);
        return string.Join(Environment.NewLine, messages);
    }
}
