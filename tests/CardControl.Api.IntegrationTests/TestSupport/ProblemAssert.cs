using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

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

    /// <summary>The <c>traceId</c> of an error body: it is also in the API's log entry for the request.</summary>
    public static string TraceIdOf(string problemBody)
    {
        using var document = JsonDocument.Parse(problemBody);
        return document.RootElement.GetProperty("traceId").GetString()!;
    }

    /// <summary>The error body with the one field that must differ between two requests removed.</summary>
    public static string WithoutTraceId(string problemBody)
    {
        var problem = JsonNode.Parse(problemBody)!.AsObject();
        problem.Remove("traceId");
        return problem.ToJsonString();
    }
}
