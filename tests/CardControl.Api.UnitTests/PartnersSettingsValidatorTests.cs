using CardControl.Api.Entitlement;
using Microsoft.Extensions.Options;

namespace CardControl.Api.UnitTests;

/// <summary>
/// The partner settings are checked when the app starts, and a failure names the setting (design §6). The
/// integration tests show that the app really refuses to start; these cover every rule and its limit.
/// </summary>
public class PartnersSettingsValidatorTests
{
    private static ValidateOptionsResult Validate(params PartnerSettings[] partners)
    {
        var settings = new PartnersSettings();
        settings.AddRange(partners);
        return new PartnersSettingsValidator().Validate(null, settings);
    }

    private static PartnerSettings Partner(string clientId, params string[] corporates) =>
        new() { ClientId = clientId, AllowedCorporates = [.. corporates] };

    private static string Failures(ValidateOptionsResult result) => string.Join(" | ", result.Failures ?? []);

    [Fact]
    [Trait("AC", "CFG-04")]
    public void Validate_WellFormedPartners_ReturnsSuccess()
    {
        var result = Validate(Partner("partner-app", "CORP-1001", "CORP-2002"), Partner("other-partner", "CORP-3003"));

        Assert.True(result.Succeeded, Failures(result));
    }

    [Fact]
    [Trait("AC", "CFG-04")]
    public void Validate_ClientIdOf128AndCorporateOf64Characters_ReturnsSuccess()
    {
        var result = Validate(Partner(new string('p', 128), new string('C', 64)));

        Assert.True(result.Succeeded, Failures(result));
    }

    [Fact]
    [Trait("AC", "CFG-04")]
    public void Validate_NamesDifferingOnlyInCase_AreDifferentPartnersAndCorporates()
    {
        var result = Validate(Partner("partner-app", "CORP-1001", "corp-1001"), Partner("Partner-App", "CORP-1001"));

        Assert.True(result.Succeeded, Failures(result));
    }

    [Fact]
    [Trait("AC", "CFG-04")]
    public void Validate_NoPartner_ReturnsFailure()
    {
        var result = Validate();

        Assert.True(result.Failed);
        Assert.Contains("Partners needs at least one partner", Failures(result));
    }

    [Theory]
    [Trait("AC", "CFG-04")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    [InlineData("partner\u0007app")]
    [InlineData("partner\napp")]
    public void Validate_BlankOrControlCharClientId_ReturnsFailure(string clientId)
    {
        var result = Validate(Partner(clientId, "CORP-1001"));

        Assert.True(result.Failed);
        Assert.Contains("Partners:0:ClientId", Failures(result));
    }

    [Fact]
    [Trait("AC", "CFG-04")]
    public void Validate_ClientIdOf129Characters_ReturnsFailure()
    {
        var result = Validate(Partner(new string('p', 129), "CORP-1001"));

        Assert.True(result.Failed);
        Assert.Contains("Partners:0:ClientId", Failures(result));
    }

    [Fact]
    [Trait("AC", "CFG-04")]
    public void Validate_DuplicateClientId_ReturnsFailureNamingTheSecond()
    {
        var result = Validate(Partner("partner-app", "CORP-1001"), Partner("partner-app", "CORP-2002"));

        Assert.True(result.Failed);
        Assert.Contains("Partners:1:ClientId 'partner-app' is used more than once", Failures(result));
    }

    [Fact]
    [Trait("AC", "CFG-04")]
    public void Validate_PartnerWithoutCorporates_ReturnsFailure()
    {
        var result = Validate(Partner("partner-app"));

        Assert.True(result.Failed);
        Assert.Contains("Partners:0:AllowedCorporates needs at least one corporate", Failures(result));
    }

    [Theory]
    [Trait("AC", "CFG-04")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("CORP\u0007")]
    [InlineData("CORP\r\nforged log line")]
    public void Validate_BlankOrControlCharCorporate_ReturnsFailure(string corporate)
    {
        var result = Validate(Partner("partner-app", "CORP-1001", corporate));

        Assert.True(result.Failed);
        Assert.Contains("Partners:0:AllowedCorporates:1", Failures(result));
    }

    [Fact]
    [Trait("AC", "CFG-04")]
    public void Validate_CorporateOf65Characters_ReturnsFailure()
    {
        // The request's corporateId is limited to 64 characters, so a longer one here could never match.
        var result = Validate(Partner("partner-app", "CORP-1001", new string('C', 65)));

        Assert.True(result.Failed);
        Assert.Contains("Partners:0:AllowedCorporates:1", Failures(result));
    }

    [Fact]
    [Trait("AC", "CFG-04")]
    public void Validate_DuplicateCorporate_ReturnsFailureNamingTheSecond()
    {
        var result = Validate(Partner("partner-app", "CORP-1001", "CORP-1001"));

        Assert.True(result.Failed);
        Assert.Contains("Partners:0:AllowedCorporates:1 'CORP-1001' is listed more than once", Failures(result));
    }

    [Fact]
    [Trait("AC", "CFG-04")]
    public void Validate_SameCorporateForTwoPartners_ReturnsSuccess()
    {
        var result = Validate(Partner("partner-app", "CORP-1001"), Partner("other-partner", "CORP-1001"));

        Assert.True(result.Succeeded, Failures(result));
    }

    [Fact]
    [Trait("AC", "CFG-04")]
    public void Validate_SeveralProblems_ReturnsAllFailures()
    {
        // Whoever fixes the settings shouldn't need one restart per mistake.
        var result = Validate(Partner("", "CORP-1001"), Partner("second"), Partner("third", "", "CORP-3003", "CORP-3003"));

        var failures = Failures(result);
        Assert.Contains("Partners:0:ClientId", failures);
        Assert.Contains("Partners:1:AllowedCorporates needs at least one corporate", failures);
        Assert.Contains("Partners:2:AllowedCorporates:0", failures);
        Assert.Contains("Partners:2:AllowedCorporates:2 'CORP-3003' is listed more than once", failures);
    }
}
