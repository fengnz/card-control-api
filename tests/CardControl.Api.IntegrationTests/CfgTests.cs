using System.Net;
using System.Net.Http.Json;
using CardControl.Api.IntegrationTests.TestSupport;

namespace CardControl.Api.IntegrationTests;

public class CfgTests
{
    /// <summary>
    /// The committed Development settings, including both downstream addresses, pass startup validation. Only the
    /// JWE key differs from them: the dev key is generated locally and isn't committed (design D14).
    /// </summary>
    [Fact]
    [Trait("AC", "CFG-01")]
    public async Task App_starts_with_the_committed_Development_settings()
    {
        using var factory = new StubbedApiFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/healthz");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<HealthResponse>();
        Assert.Equal("ok", body?.Status);
    }

    private sealed record HealthResponse(string Status);
}
