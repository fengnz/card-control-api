using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using CardControl.Api.IntegrationTests.TestSupport;

namespace CardControl.Api.IntegrationTests;

/// <summary>
/// The card must belong to the corporate the partner named (design §4.3), against the real starter stubs: the
/// card platform's state and audit trail show that nothing was changed. Each test gets fresh seed data.
/// </summary>
public class OwnershipTests
{
    [Fact]
    [Trait("AC", "ENT-03")]
    public async Task Card_of_another_corporate_is_not_found_and_is_left_alone()
    {
        using var factory = new StubbedApiFactory();

        // 4012888888881881 is a CORP-2002 card, and the request says CORP-1001.
        using var response = await factory.SendAsync(factory.RequestFor(TestPans.CorporateTwoActive));

        await response.IsProblemAsync(HttpStatusCode.NotFound, "CardNotFound");
        await AssertUntouchedAsync(factory, TestPans.CorporateTwoActiveCardToken);
    }

    [Fact]
    [Trait("AC", "ENT-04")]
    public async Task Card_with_no_corporate_is_not_found_and_is_left_alone()
    {
        using var factory = new StubbedApiFactory();

        using var response = await factory.SendAsync(factory.RequestFor(TestPans.NoCorporate));

        await response.IsProblemAsync(HttpStatusCode.NotFound, "CardNotFound");
        await AssertUntouchedAsync(factory, TestPans.NoCorporateCardToken);
    }

    [Fact]
    [Trait("AC", "ENT-05")]
    public async Task Card_the_platform_does_not_know_is_not_found()
    {
        using var factory = new StubbedApiFactory();

        using var response = await factory.SendAsync(factory.RequestFor(TestPans.UnknownToThePlatform));

        await response.IsProblemAsync(HttpStatusCode.NotFound, "CardNotFound");
        await AssertNoAuditEntriesAsync(factory);
    }

    [Fact]
    [Trait("AC", "ENT-06")]
    public async Task The_three_cases_cannot_be_told_apart()
    {
        using var factory = new StubbedApiFactory();

        var otherCorporate = await ProblemWithoutTraceIdAsync(factory, TestPans.CorporateTwoActive);
        var noCorporate = await ProblemWithoutTraceIdAsync(factory, TestPans.NoCorporate);
        var unknownCard = await ProblemWithoutTraceIdAsync(factory, TestPans.UnknownToThePlatform);

        Assert.Equal(otherCorporate, noCorporate);
        Assert.Equal(otherCorporate, unknownCard);
    }

    /// <summary>Sends a lock as CORP-1001, and returns the error body with the one field that must differ removed.</summary>
    private static async Task<string> ProblemWithoutTraceIdAsync(StubbedApiFactory factory, string pan)
    {
        using var response = await factory.SendAsync(factory.RequestFor(pan));

        var body = await response.IsProblemAsync(HttpStatusCode.NotFound, "CardNotFound");
        var problem = JsonNode.Parse(body)!.AsObject();
        problem.Remove("traceId");
        return problem.ToJsonString();
    }

    private static async Task AssertUntouchedAsync(StubbedApiFactory factory, string cardToken)
    {
        await AssertNoAuditEntriesAsync(factory);
        using var cardPlatform = factory.CreateCardPlatformClient();
        var card = await cardPlatform.GetFromJsonAsync<CardView>($"/cards/{cardToken}");
        Assert.Equal("Active", card?.Status);
    }

    /// <summary>No lock or unlock reached the card platform: it records every attempt, including rejected ones.</summary>
    private static async Task AssertNoAuditEntriesAsync(StubbedApiFactory factory)
    {
        using var cardPlatform = factory.CreateCardPlatformClient();
        var audit = await cardPlatform.GetFromJsonAsync<JsonNode[]>("/admin/audit");
        Assert.Empty(audit!);
    }

    private sealed record CardView(string Status);
}
