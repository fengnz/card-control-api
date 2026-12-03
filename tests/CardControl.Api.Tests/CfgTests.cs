using System.Net;
using System.Net.Http.Json;
using CardControl.Api.Tests.TestSupport;

namespace CardControl.Api.Tests;

public class CfgTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Fact]
    [Trait("AC", "CFG-01")]
    public async Task App_starts_with_the_committed_Development_settings()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/healthz");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<HealthResponse>();
        Assert.Equal("ok", body?.Status);
    }

    private sealed record HealthResponse(string Status);
}
