using System.Net;
using System.Text.Json;
using CardControl.Api.IntegrationTests.TestSupport;
using Microsoft.Extensions.Logging;

namespace CardControl.Api.IntegrationTests;

/// <summary>
/// Exactly what the API sends to the tokenisation API and the card platform (the Fakes layer records every
/// request). The starter stub trims <c>initiatingUser</c> itself, so only the request the API sends can show that
/// the API trims it too.
/// </summary>
public class DownstreamRequestTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    /// <summary>Each test starts with nothing recorded or logged.</summary>
    public DownstreamRequestTests(ApiFactory factory)
    {
        _factory = factory;
        _factory.Downstream.Reset();
        _factory.Logs.Clear();
    }

    [Theory]
    [Trait("AC", "AUD-01")]
    [Trait("AC", "OPS-01")]
    [InlineData(CardRequest.LockRoute, "lock")]
    [InlineData(CardRequest.UnlockRoute, "unlock")]
    public async Task Request_is_tokenised_then_checked_then_sent_with_the_trimmed_user_and_the_partner(string route, string action)
    {
        var request = _factory.RequestFor(TestPans.CorporateOneActive, route) with { InitiatingUser = ["  jane.smith@acme.example\t "] };

        using var response = await _factory.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var sent = _factory.Downstream.Requests;
        Assert.Collection(
            sent,
            tokenise =>
            {
                Assert.Equal(HttpMethod.Post, tokenise.Method);
                Assert.Equal("/tokens", tokenise.Path);
                Assert.Equal(TestPans.CorporateOneActive, Field(tokenise, "pan"));
            },
            read =>
            {
                Assert.Equal(HttpMethod.Get, read.Method);
                Assert.Equal($"/cards/{FakeDownstream.CardToken}", read.Path);
            },
            change =>
            {
                Assert.Equal(HttpMethod.Post, change.Method);
                Assert.Equal($"/cards/{FakeDownstream.CardToken}/{action}", change.Path);
                Assert.Equal("jane.smith@acme.example", Field(change, "initiatingUser"));
                Assert.Equal("partner-app", Field(change, "channel"));
            });
    }

    [Fact]
    [Trait("AC", "AUD-01")]
    public async Task Channel_and_user_come_from_the_token_and_the_header_never_from_the_body()
    {
        // A second configured partner, so that the channel is shown to follow the token and not a constant.
        using var factory = new ApiFactory(new Dictionary<string, string?>
        {
            ["Partners:1:ClientId"] = "other-partner",
            ["Partners:1:AllowedCorporates:0"] = "CORP-1001",
        });
        var encryptedPan = factory.EncryptPan(TestPans.CorporateOneActive);
        var request = factory.RequestFor(TestPans.CorporateOneActive) with
        {
            InitiatingUser = ["jane.smith@acme.example"],
            RawBody = $$"""
                {"corporateId":"CORP-1001","encryptedPan":"{{encryptedPan}}","channel":"spoofed","initiatingUser":"spoofed"}
                """,
        };

        using var response = await factory.SendAsync(request, new TokenSpec { AuthorizedParty = "other-partner" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var change = factory.Downstream.Requests.Last();
        Assert.Equal("jane.smith@acme.example", Field(change, "initiatingUser"));
        Assert.Equal("other-partner", Field(change, "channel"));
    }

    [Fact]
    public async Task Pan_goes_only_to_the_tokenisation_API_and_never_comes_back()
    {
        var encryptedPan = _factory.EncryptPan(TestPans.CorporateOneActive);
        var request = _factory.RequestFor(TestPans.CorporateOneActive) with { EncryptedPan = encryptedPan };

        using var response = await _factory.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var responseBody = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(TestPans.CorporateOneActive, responseBody);
        Assert.DoesNotContain(encryptedPan, responseBody);

        var sent = _factory.Downstream.Requests;
        Assert.Equal(3, sent.Count); // tokenise, read the card, change the card
        Assert.Contains(TestPans.CorporateOneActive, sent[0].Body);
        foreach (var call in sent)
            Assert.DoesNotContain(encryptedPan, call.Body);
        foreach (var call in sent.Skip(1))
            Assert.DoesNotContain(TestPans.CorporateOneActive, call.Body);
    }

    [Fact]
    [Trait("AC", "AUD-03")]
    [Trait("AC", "PAN-01")]
    public async Task Success_is_logged_once_with_the_partner_and_the_card_and_without_the_user_or_the_pan()
    {
        const string user = "log-check.user@acme.example";
        var encryptedPan = _factory.EncryptPan(TestPans.CorporateOneActive);
        var request = _factory.RequestFor(TestPans.CorporateOneActive) with
        {
            EncryptedPan = encryptedPan,
            InitiatingUser = [user],
        };

        using var response = await _factory.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var entry = Assert.Single(_factory.Logs.Entries, e => e.Message.Contains(FakeDownstream.CardToken));
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Contains("partner-app", entry.Message);
        Assert.Contains("CORP-1001", entry.Message);
        // Who made the change is in the card platform's audit trail; no log entry keeps a copy (design §4.5, D30).
        Assert.DoesNotContain(_factory.Logs.Entries, e => e.Everything.Contains(user));
        // Nothing the API logs, for this request or any other, contains the PAN or its JWE (ApiFactory.SendAsync scans it as well, at every level).
        Assert.DoesNotContain(_factory.Logs.Entries, e => e.Message.Contains(TestPans.CorporateOneActive) || e.Message.Contains(encryptedPan));
    }

    private static string? Field(RecordedRequest request, string name)
    {
        using var document = JsonDocument.Parse(request.Body!);
        return document.RootElement.GetProperty(name).GetString();
    }
}
