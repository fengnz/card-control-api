using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CardControl.Api.IntegrationTests.TestSupport;

namespace CardControl.Api.IntegrationTests;

/// <summary>
/// What the API says when the real card platform stub refuses a change (design §5), and what it says when the stub is
/// failing (the Stubs layer, design D10). The card platform's own audit trail shows what reached it. Each test gets
/// fresh seed data.
/// </summary>
public class CardPlatformAnswerTests
{
    private sealed record AuditEntry(string Action, string Outcome, string InitiatingUser, string? Channel);

    private sealed record CardView(string Status);

    private static async Task<AuditEntry[]> AuditOfAsync(StubbedApiFactory factory, string cardToken)
    {
        using var cardPlatform = factory.CreateCardPlatformClient();
        return (await cardPlatform.GetFromJsonAsync<AuditEntry[]>($"/cards/{cardToken}/audit"))!;
    }

    private static async Task<string> StatusOfAsync(StubbedApiFactory factory, string cardToken)
    {
        using var cardPlatform = factory.CreateCardPlatformClient();
        return (await cardPlatform.GetFromJsonAsync<CardView>($"/cards/{cardToken}"))!.Status;
    }

    private static async Task SetFaultsAsync(StubbedApiFactory factory, int latencyMs, double errorRate)
    {
        using var cardPlatform = factory.CreateCardPlatformClient();
        using var response = await cardPlatform.PutAsJsonAsync("/admin/faults", new { latencyMs, errorRate });
        response.EnsureSuccessStatusCode();
    }

    // ---- OPS-03 to OPS-05: the card platform refuses the change, and the API says so with the same status and code ----

    [Fact]
    [Trait("AC", "OPS-03")]
    public async Task Lock_returns_409_when_the_card_is_already_locked_and_the_attempt_is_in_the_audit_trail()
    {
        using var factory = new StubbedApiFactory();

        using var response = await factory.SendAsync(factory.RequestFor(TestPans.CorporateOneLocked, CardRequest.LockRoute));

        var body = await response.IsProblemAsync(HttpStatusCode.Conflict, "CardAlreadyLocked");
        AssertOnlyOurOwnText(body, "The card is already locked");
        var entry = Assert.Single(await AuditOfAsync(factory, TestPans.LockedCardToken));
        Assert.Equal(("Lock", "CardAlreadyLocked", "jane.smith@acme.example", "partner-app"), (entry.Action, entry.Outcome, entry.InitiatingUser, entry.Channel));
        Assert.Equal("Locked", await StatusOfAsync(factory, TestPans.LockedCardToken));
    }

    [Fact]
    [Trait("AC", "OPS-04")]
    public async Task Unlock_returns_409_when_the_card_is_not_locked_and_the_attempt_is_in_the_audit_trail()
    {
        using var factory = new StubbedApiFactory();

        using var response = await factory.SendAsync(factory.RequestFor(TestPans.CorporateOneActive, CardRequest.UnlockRoute));

        var body = await response.IsProblemAsync(HttpStatusCode.Conflict, "CardNotLocked");
        AssertOnlyOurOwnText(body, "The card isn't locked");
        var entry = Assert.Single(await AuditOfAsync(factory, TestPans.ActiveCardToken));
        Assert.Equal(("Unlock", "CardNotLocked", "jane.smith@acme.example", "partner-app"), (entry.Action, entry.Outcome, entry.InitiatingUser, entry.Channel));
        Assert.Equal("Active", await StatusOfAsync(factory, TestPans.ActiveCardToken));
    }

    [Theory]
    [Trait("AC", "OPS-05")]
    [InlineData(CardRequest.LockRoute, "Lock")]
    [InlineData(CardRequest.UnlockRoute, "Unlock")]
    public async Task Lock_and_unlock_return_422_when_the_card_is_cancelled_and_the_attempt_is_in_the_audit_trail(string route, string action)
    {
        using var factory = new StubbedApiFactory();
        var request = factory.RequestFor(TestPans.CorporateTwoCancelled, route) with { CorporateId = "CORP-2002" };

        using var response = await factory.SendAsync(request);

        var body = await response.IsProblemAsync(HttpStatusCode.UnprocessableEntity, "CardCancelled");
        AssertOnlyOurOwnText(body, "The card is cancelled");
        var entry = Assert.Single(await AuditOfAsync(factory, TestPans.CancelledCardToken));
        Assert.Equal((action, "CardCancelled"), (entry.Action, entry.Outcome));
        Assert.Equal("Cancelled", await StatusOfAsync(factory, TestPans.CancelledCardToken));
    }

    [Fact]
    [Trait("AC", "OPS-03")]
    public async Task Repeating_a_lock_gives_200_and_then_409_so_a_partner_can_tell_that_the_card_is_in_the_state_it_asked_for()
    {
        using var factory = new StubbedApiFactory();

        using var first = await factory.SendAsync(factory.RequestFor(TestPans.CorporateOneActive, CardRequest.LockRoute));
        using var second = await factory.SendAsync(factory.RequestFor(TestPans.CorporateOneActive, CardRequest.LockRoute));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        await second.IsProblemAsync(HttpStatusCode.Conflict, "CardAlreadyLocked");
        Assert.Equal(["Success", "CardAlreadyLocked"], (await AuditOfAsync(factory, TestPans.ActiveCardToken)).Select(e => e.Outcome));
    }

    /// <summary>The partner gets this API's title, not the card platform's text, and no card data.</summary>
    private static void AssertOnlyOurOwnText(string body, string expectedTitle)
    {
        using var document = JsonDocument.Parse(body);
        Assert.Equal(expectedTitle, document.RootElement.GetProperty("title").GetString());
        Assert.False(document.RootElement.TryGetProperty("detail", out _), $"unexpected detail in {body}");
        Assert.DoesNotContain("no changes are permitted", body);
        Assert.DoesNotContain("ctok_", body);
    }

    // ---- DS-01 and DS-04: the card platform is failing or slow ----

    [Theory]
    [Trait("AC", "DS-01")]
    [InlineData(CardRequest.LockRoute)]
    [InlineData(CardRequest.UnlockRoute)]
    public async Task Returns_503_without_the_card_platforms_text_when_every_card_platform_call_fails(string route)
    {
        using var factory = new StubbedApiFactory();
        await SetFaultsAsync(factory, latencyMs: 0, errorRate: 1);

        using var response = await factory.SendAsync(factory.RequestFor(TestPans.CorporateOneLocked, route));

        var body = await response.IsProblemAsync(HttpStatusCode.ServiceUnavailable, "DownstreamUnavailable");
        Assert.DoesNotContain("Injected fault", body);
        Assert.DoesNotContain("ServiceUnavailable", body);
        // The failing read came first, so nothing was changed and nothing was recorded.
        await SetFaultsAsync(factory, latencyMs: 0, errorRate: 0);
        Assert.Empty(await AuditOfAsync(factory, TestPans.LockedCardToken));
        Assert.Equal("Locked", await StatusOfAsync(factory, TestPans.LockedCardToken));
    }

    [Fact]
    [Trait("AC", "DS-04")]
    public async Task Returns_504_when_the_card_platform_is_slower_than_the_timeout()
    {
        using var factory = new StubbedApiFactory(new Dictionary<string, string?> { ["CardPlatform:Timeout"] = "00:00:00.150" });
        await SetFaultsAsync(factory, latencyMs: 1500, errorRate: 0);

        using var response = await factory.SendAsync(factory.RequestFor(TestPans.CorporateOneActive, CardRequest.LockRoute));

        await response.IsProblemAsync(HttpStatusCode.GatewayTimeout, "DownstreamTimeout");
        await SetFaultsAsync(factory, latencyMs: 0, errorRate: 0);
        Assert.Empty(await AuditOfAsync(factory, TestPans.ActiveCardToken));
        Assert.Equal("Active", await StatusOfAsync(factory, TestPans.ActiveCardToken));
    }
}
