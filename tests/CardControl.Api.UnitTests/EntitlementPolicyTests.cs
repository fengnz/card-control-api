using CardControl.Api.Entitlement;
using CardControl.Api.Errors;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace CardControl.Api.UnitTests;

/// <summary>
/// Which partner may act for which corporate, and whether a card belongs to it (design §4.3), without a host. The
/// integration tests show that these checks run in the right place and order; these show the rules at their edges.
/// </summary>
public class EntitlementPolicyTests
{
    private static readonly EntitlementPolicy Policy = PolicyFor(
        Partner("partner-app", "CORP-1001", "CORP-2002"),
        Partner("other-partner", "CORP-3003"));

    private static EntitlementPolicy PolicyFor(params PartnerSettings[] partners)
    {
        var settings = new PartnersSettings();
        settings.AddRange(partners);
        return new EntitlementPolicy(Options.Create(settings));
    }

    private static PartnerSettings Partner(string clientId, params string[] corporates) =>
        new() { ClientId = clientId, AllowedCorporates = [.. corporates] };

    // ---- The allow-list: ENT-01 and ENT-02 ----

    [Theory]
    [Trait("AC", "ENT-01")]
    [InlineData("CORP-1001")]
    [InlineData("CORP-2002")]
    public void EnsureEnabled_CorporateEnabledForPartner_Allows(string corporate)
    {
        Assert.Null(Record.Exception(() => Policy.EnsureEnabled("partner-app", corporate)));
    }

    [Theory]
    [Trait("AC", "ENT-01")]
    [InlineData("CORP-3003")] // another partner's corporate
    [InlineData("CORP-9999")] // nobody's
    [InlineData("corp-1001")] // a corporate ID is case-sensitive
    [InlineData("CORP-1001 ")] // and compared exactly, not trimmed
    [InlineData(" CORP-1001")]
    [InlineData("CORP-1001\u0000")]
    [InlineData("")]
    public void EnsureEnabled_CorporateNotEnabledForPartner_ThrowsCorporateNotEnabled(string corporate)
    {
        AssertNotEnabled(() => Policy.EnsureEnabled("partner-app", corporate));
    }

    [Theory]
    [Trait("AC", "ENT-02")]
    [InlineData("unknown-partner", "CORP-1001")]
    [InlineData("Partner-App", "CORP-1001")] // a client ID is case-sensitive too
    [InlineData("partner-app ", "CORP-1001")]
    [InlineData("", "CORP-1001")]
    [InlineData("other-partner", "CORP-1001")] // a partner can't borrow another partner's corporate
    public void EnsureEnabled_UnconfiguredPartner_ThrowsCorporateNotEnabled(string partner, string corporate)
    {
        AssertNotEnabled(() => Policy.EnsureEnabled(partner, corporate));
    }

    [Fact]
    [Trait("AC", "ENT-02")]
    public void EnsureEnabled_TwoPartners_EachGetsOnlyItsOwnCorporates()
    {
        Assert.Null(Record.Exception(() => Policy.EnsureEnabled("other-partner", "CORP-3003")));
        AssertNotEnabled(() => Policy.EnsureEnabled("other-partner", "CORP-2002"));
    }

    [Fact]
    [Trait("AC", "ENT-01")]
    [Trait("AC", "ENT-02")]
    public void EnsureEnabled_UnknownPartnerOrDisabledCorporate_GivesTheSameAnswer()
    {
        var unknownPartner = Assert.IsType<ApiException>(Record.Exception(() => Policy.EnsureEnabled("unknown-partner", "CORP-1001")));
        var notEnabled = Assert.IsType<ApiException>(Record.Exception(() => Policy.EnsureEnabled("partner-app", "CORP-3003")));

        Assert.Equal(unknownPartner.StatusCode, notEnabled.StatusCode);
        Assert.Equal(unknownPartner.Code, notEnabled.Code);
        Assert.Equal(unknownPartner.Message, notEnabled.Message);
        Assert.Equal(unknownPartner.Detail, notEnabled.Detail);
    }

    // ---- Ownership: ENT-03, ENT-04 and ENT-06 ----

    [Fact]
    [Trait("AC", "ENT-03")]
    public void EnsureOwns_CardOfRequestedCorporate_Allows()
    {
        Assert.Null(Record.Exception(() => Policy.EnsureOwns("CORP-1001", "CORP-1001")));
    }

    [Theory]
    [Trait("AC", "ENT-03")]
    [InlineData("CORP-2002", "CORP-1001")] // the partner's other corporate: the allow-list alone would let this through
    [InlineData("CORP-3003", "CORP-1001")]
    [InlineData("corp-1001", "CORP-1001")]
    [InlineData("CORP-1001 ", "CORP-1001")]
    [InlineData("CORP-1001", "CORP-1001 ")]
    public void EnsureOwns_CardOfAnotherCorporate_ThrowsCardNotFound(string cardCorporate, string requestedCorporate)
    {
        AssertCardNotFound(() => Policy.EnsureOwns(cardCorporate, requestedCorporate));
    }

    [Theory]
    [Trait("AC", "ENT-04")]
    [InlineData(null)]
    [InlineData("")]
    public void EnsureOwns_CardWithNoCorporate_ThrowsCardNotFound(string? cardCorporate)
    {
        AssertCardNotFound(() => Policy.EnsureOwns(cardCorporate, "CORP-1001"));
    }

    [Fact]
    [Trait("AC", "ENT-06")]
    public void EnsureOwns_OtherCorporateNoCorporateOrUnknownCard_GiveTheSameAnswer()
    {
        // The unknown card comes from the card platform's 404, which the client turns into CardErrors.NotFound().
        var exceptions = new[]
        {
            Record.Exception(() => Policy.EnsureOwns("CORP-2002", "CORP-1001")),
            Record.Exception(() => Policy.EnsureOwns(null, "CORP-1001")),
            CardErrors.NotFound(),
        }.Cast<ApiException>().ToArray();

        Assert.All(exceptions, e => Assert.Equal(StatusCodes.Status404NotFound, e.StatusCode));
        Assert.Single(exceptions.Select(e => (e.Code, e.Message, e.Detail)).Distinct());
        Assert.Null(exceptions[0].Detail);
    }

    private static void AssertNotEnabled(Action act)
    {
        var exception = Assert.IsType<ApiException>(Record.Exception(act));
        Assert.Equal(StatusCodes.Status403Forbidden, exception.StatusCode);
        Assert.Equal(ErrorCodes.CorporateNotEnabled, exception.Code);
        Assert.True(exception.IsRejection, "the allow-list is a refusal by this API and must be logged as one");
    }

    private static void AssertCardNotFound(Action act)
    {
        var exception = Assert.IsType<ApiException>(Record.Exception(act));
        Assert.Equal(StatusCodes.Status404NotFound, exception.StatusCode);
        Assert.Equal(ErrorCodes.CardNotFound, exception.Code);
        Assert.Null(exception.Detail);
        Assert.True(exception.IsRejection, "the ownership check is a refusal by this API and must be logged as one");
    }
}
