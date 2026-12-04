using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CardControl.Api.IntegrationTests.TestSupport;

namespace CardControl.Api.IntegrationTests;

/// <summary>
/// Lock and unlock against the real starter stubs (the Stubs layer, design D10): the card platform's state and
/// audit trail show what actually happened. Each test gets fresh seed data.
/// </summary>
public class CardOperationTests
{
    [Fact]
    [Trait("AC", "OPS-01")]
    public async Task Lock_locks_an_active_card_and_returns_only_a_summary()
    {
        using var factory = new StubbedApiFactory();

        using var response = await factory.SendAsync(factory.RequestFor(TestPans.CorporateOneActive, CardRequest.LockRoute));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        Assert.Equal("Locked", root.GetProperty("status").GetString());
        Assert.Equal("411111******1111", root.GetProperty("maskedPan").GetString());
        Assert.True(root.GetProperty("updatedAt").TryGetDateTimeOffset(out _), "updatedAt isn't a timestamp");
        // The summary is exactly these three fields: no card token, no cardholder name.
        Assert.Equal(["maskedPan", "status", "updatedAt"], root.EnumerateObject().Select(p => p.Name).Order());
        Assert.DoesNotContain("ctok_", body);
        Assert.DoesNotContain("Aroha", body);
        Assert.DoesNotContain(TestPans.CorporateOneActive, body);

        Assert.Equal("Locked", (await GetCardAsync(factory, TestPans.ActiveCardToken)).Status);
    }

    [Fact]
    [Trait("AC", "OPS-02")]
    public async Task Unlock_unlocks_a_locked_card()
    {
        using var factory = new StubbedApiFactory();

        using var response = await factory.SendAsync(factory.RequestFor(TestPans.CorporateOneLocked, CardRequest.UnlockRoute));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var summary = await response.Content.ReadFromJsonAsync<Summary>();
        Assert.Equal("Active", summary?.Status);
        Assert.Equal("Active", (await GetCardAsync(factory, TestPans.LockedCardToken)).Status);
    }

    [Fact]
    [Trait("AC", "ENT-03")]
    public async Task Lock_works_for_the_partners_second_enabled_corporate()
    {
        using var factory = new StubbedApiFactory();

        using var response = await factory.SendAsync(
            factory.RequestFor(TestPans.CorporateTwoActive) with { CorporateId = "CORP-2002" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Locked", (await GetCardAsync(factory, TestPans.CorporateTwoActiveCardToken)).Status);
    }

    [Theory]
    [Trait("AC", "AUD-01")]
    [InlineData(CardRequest.LockRoute, TestPans.CorporateOneActive, TestPans.ActiveCardToken, "Lock")]
    [InlineData(CardRequest.UnlockRoute, TestPans.CorporateOneLocked, TestPans.LockedCardToken, "Unlock")]
    public async Task Audit_trail_records_the_initiating_user_and_the_partner_as_the_channel(
        string route, string pan, string cardToken, string action)
    {
        using var factory = new StubbedApiFactory();
        var request = factory.RequestFor(pan, route) with { InitiatingUser = ["  jane.smith@acme.example  "] };

        using var response = await factory.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var cardPlatform = factory.CreateCardPlatformClient();
        var audit = await cardPlatform.GetFromJsonAsync<AuditEntry[]>($"/cards/{cardToken}/audit");
        var entry = Assert.Single(audit!);
        Assert.Equal(action, entry.Action);
        Assert.Equal("Success", entry.Outcome);
        Assert.Equal("jane.smith@acme.example", entry.InitiatingUser);
        Assert.Equal("partner-app", entry.Channel);
    }

    [Theory]
    [Trait("AC", "JWE-04")]
    [InlineData(CardRequest.LockRoute)]
    [InlineData(CardRequest.UnlockRoute)]
    public async Task A_number_that_fails_the_Luhn_check_is_refused_by_the_tokeniser_and_nothing_reaches_the_card_platform(string route)
    {
        using var factory = new StubbedApiFactory();
        const string failsLuhn = "4111111111111112";

        using var response = await factory.SendAsync(factory.RequestFor(failsLuhn, route));

        var body = await response.IsProblemAsync(HttpStatusCode.BadRequest, "InvalidPan");
        Assert.DoesNotContain(failsLuhn, body);
        using var cardPlatform = factory.CreateCardPlatformClient();
        Assert.Empty((await cardPlatform.GetFromJsonAsync<JsonElement[]>("/admin/audit"))!);
    }

    private static async Task<CardView> GetCardAsync(StubbedApiFactory factory, string cardToken)
    {
        using var cardPlatform = factory.CreateCardPlatformClient();
        return (await cardPlatform.GetFromJsonAsync<CardView>($"/cards/{cardToken}"))!;
    }

    private sealed record Summary(string Status, string MaskedPan, DateTimeOffset UpdatedAt);

    private sealed record CardView(string Status);

    private sealed record AuditEntry(string Action, string Outcome, string InitiatingUser, string? Channel);
}
