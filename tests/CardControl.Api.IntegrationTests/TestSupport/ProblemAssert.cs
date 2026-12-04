using System.Net;
using System.Text.Json;

namespace CardControl.Api.IntegrationTests.TestSupport;

public static class ProblemAssert
{
    /// <summary>
    /// Asserts the error shape from design §2: <c>application/problem+json</c> with <c>status</c>, a
    /// machine-readable <c>code</c> and a <c>traceId</c>. Returns the raw body for further checks.
    /// </summary>
    public static async Task<string> IsProblemAsync(this HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var body = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;

        Assert.Equal((int)status, root.GetProperty("status").GetInt32());
        Assert.Equal(code, root.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("traceId").GetString()), "traceId is missing");

        return body;
    }
}
