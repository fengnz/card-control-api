namespace CardControl.Api.IntegrationTests.TestSupport;

/// <summary>
/// The settings a Production host needs. It loads no <c>appsettings.Development.json</c>, so everything that
/// real configuration would supply is given here (design §6).
/// </summary>
public static class ProductionSettings
{
    public static Dictionary<string, string?> Create(bool withPartners = true)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Authentication:Authority"] = "https://idp.example.com",
            ["Authentication:Audience"] = TestTokenIssuer.Audience,
            ["Tokenisation:BaseUrl"] = "https://tokenisation.example.com/",
            ["CardPlatform:BaseUrl"] = "https://card-platform.example.com/",
        };

        if (withPartners)
        {
            settings["Partners:0:ClientId"] = "partner-app";
            settings["Partners:0:AllowedCorporates:0"] = "CORP-1001";
        }

        return settings;
    }
}
