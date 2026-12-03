using System.Net;
using CardControl.Api.Tests.TestSupport;

namespace CardControl.Api.Tests;

/// <summary>
/// Which corporates a partner may act for (design §4.3). The allow-list is checked before the PAN is decrypted and
/// before anything is sent downstream, so these tests use fakes and assert that nothing was sent.
/// </summary>
public class EntitlementTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public EntitlementTests(ApiFactory factory)
    {
        _factory = factory;
        _factory.Downstream.Reset();
    }

    // ---- ENT-01: the corporate isn't one of the partner's ----

    [Theory]
    [Trait("AC", "ENT-01")]
    [InlineData("CORP-3003")] // a real corporate, enabled for nobody
    [InlineData("corp-1001")] // compared exactly: case matters
    [InlineData("CORP-1001 ")] // and so does a trailing space
    [InlineData("CORP-10010")] // and a longer value that starts the same way
    [InlineData("NO-SUCH-CORPORATE")]
    public async Task Corporate_that_is_not_enabled_is_rejected_before_the_pan_is_decrypted(string corporateId)
    {
        // The encrypted PAN is garbage on purpose: getting 403 and not 400 InvalidEncryptedPan shows the
        // allow-list ran first.
        using var response = await _factory.SendAsync(
            _factory.RequestFor(TestPans.CorporateOneActive) with { CorporateId = corporateId, EncryptedPan = "not-a-real-jwe" });

        var body = await response.IsProblemAsync(HttpStatusCode.Forbidden, "CorporateNotEnabled");
        Assert.DoesNotContain(corporateId.Trim(), body); // the value isn't echoed
        Assert.Empty(_factory.Downstream.Requests);
    }

    [Theory]
    [Trait("AC", "ENT-01")]
    [InlineData("CORP-1001")]
    [InlineData("CORP-2002")]
    public async Task Each_enabled_corporate_passes_the_allow_list(string corporateId)
    {
        using var response = await _factory.SendAsync(_factory.RequestFor(TestPans.CorporateOneActive) with { CorporateId = corporateId });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ---- ENT-02: the partner isn't configured ----

    [Theory]
    [Trait("AC", "ENT-02")]
    [InlineData("unknown-partner")] // holds the role, but has no entry in Partners
    [InlineData("Partner-App")] // the client ID is compared exactly too
    [InlineData("partner-app ")]
    public async Task Partner_that_is_not_configured_is_rejected_whatever_corporate_it_names(string clientId)
    {
        var token = new TokenSpec { AuthorizedParty = clientId };

        using var response = await _factory.SendAsync(_factory.RequestFor(TestPans.CorporateOneActive), token);

        // The same answer as a corporate that isn't enabled, so the response doesn't say which one it was.
        await response.IsProblemAsync(HttpStatusCode.Forbidden, "CorporateNotEnabled");
        Assert.Empty(_factory.Downstream.Requests);
    }
}
