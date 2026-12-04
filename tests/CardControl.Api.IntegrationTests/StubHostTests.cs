using System.Net;
using System.Net.Http.Json;

namespace CardControl.Api.IntegrationTests;

/// <summary>
/// Proves the starter stubs can be hosted in-process, which the Stubs-layer tests in later steps rely on.
/// </summary>
public class StubHostTests
{
    [Fact]
    public async Task Card_platform_stub_runs_in_process()
    {
        await using var stub = StubHost.CreateCardPlatform();
        using var client = stub.CreateClient();

        var health = await client.GetAsync("/healthz");
        var seededCard = await client.GetAsync("/cards/ctok_8f3a1c2e9b7d4a01");

        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal(HttpStatusCode.OK, seededCard.StatusCode);
    }

    [Fact]
    public async Task Tokenisation_stub_runs_in_process()
    {
        await using var stub = StubHost.CreateTokenisation();
        using var client = stub.CreateClient();

        var health = await client.GetAsync("/healthz");
        var token = await client.PostAsJsonAsync("/tokens", new { pan = "4111111111111111" });

        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Equal(HttpStatusCode.OK, token.StatusCode);
    }

    [Fact]
    public async Task Each_card_platform_instance_starts_from_seed_data()
    {
        await using (var first = StubHost.CreateCardPlatform())
        {
            using var client = first.CreateClient();
            var lockRequest = new { initiatingUser = "test.user", channel = "tests" };
            var locked = await client.PostAsJsonAsync("/cards/ctok_8f3a1c2e9b7d4a01/lock", lockRequest);
            Assert.Equal(HttpStatusCode.OK, locked.StatusCode);
        }

        await using var second = StubHost.CreateCardPlatform();
        using var freshClient = second.CreateClient();
        var card = await freshClient.GetFromJsonAsync<CardView>("/cards/ctok_8f3a1c2e9b7d4a01");

        Assert.Equal("Active", card?.Status);
    }

    private sealed record CardView(string Status);
}
