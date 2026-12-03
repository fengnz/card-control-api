using System.Net;
using System.Text.Json;
using CardControl.Api.Tests.TestSupport;

namespace CardControl.Api.Tests;

/// <summary>
/// The OpenAPI document and Swagger UI exist only in Development (design §2, D16), where they answer without a
/// token. In any other environment they aren't there, and the API is as protected as before.
/// </summary>
public class DocumentationTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public DocumentationTests(ApiFactory factory) => _factory = factory;

    // ---- DOC-01: Development ----

    [Fact]
    [Trait("AC", "DOC-01")]
    public async Task OpenApi_document_describes_lock_and_unlock_and_needs_no_token()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;

        // The two operations, and not /healthz.
        var paths = root.GetProperty("paths");
        Assert.Equal(["/v1/cards/lock", "/v1/cards/unlock"], paths.EnumerateObject().Select(p => p.Name).Order());

        foreach (var route in new[] { CardRequest.LockRoute, CardRequest.UnlockRoute })
        {
            var post = paths.GetProperty(route).GetProperty("post");

            var header = Assert.Single(post.GetProperty("parameters").EnumerateArray());
            Assert.Equal(CardRequest.InitiatingUserHeader, header.GetProperty("name").GetString());
            Assert.Equal("header", header.GetProperty("in").GetString());
            Assert.True(header.GetProperty("required").GetBoolean());

            var body = post.GetProperty("requestBody");
            Assert.True(body.GetProperty("required").GetBoolean());
            var schema = body.GetProperty("content").GetProperty("application/json").GetProperty("schema");
            Assert.Equal(["corporateId", "encryptedPan"], schema.GetProperty("required").EnumerateArray().Select(r => r.GetString()!).Order());

            var responses = post.GetProperty("responses");
            foreach (var status in new[] { "200", "400", "401", "403", "500" })
                Assert.True(responses.TryGetProperty(status, out _), $"{route} doesn't document {status}");
            Assert.True(responses.GetProperty("400").GetProperty("content").TryGetProperty("application/problem+json", out _));

            // The operation asks for the bearer scheme, so Swagger UI's Authorize button applies to it.
            Assert.True(post.GetProperty("security")[0].TryGetProperty("Bearer", out _));
        }

        var bearer = root.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer");
        Assert.Equal("http", bearer.GetProperty("type").GetString());
        Assert.Equal("bearer", bearer.GetProperty("scheme").GetString());
    }

    [Theory]
    [Trait("AC", "DOC-01")]
    [InlineData("/swagger/index.html")]
    [InlineData("/swagger")] // redirects to the page
    public async Task Swagger_UI_opens_without_a_token_and_points_at_the_document(string path)
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        // The page is configured in its script, also without a token.
        Assert.Contains("/openapi/v1.json", await client.GetStringAsync("/swagger/index.js"));
    }

    // ---- DOC-02: any other environment ----

    [Theory]
    [Trait("AC", "DOC-02")]
    [InlineData("/openapi/v1.json")]
    [InlineData("/swagger/index.html")]
    [InlineData("/swagger")]
    public async Task Outside_Development_the_documentation_is_not_there(string path)
    {
        using var factory = ProductionFactory();

        using var withToken = factory.CreatePartnerClient();
        using var withTokenResponse = await withToken.GetAsync(path);
        // The fallback policy answers every route that isn't mapped the same way, so there is nothing to probe for.
        using var anonymous = factory.CreateClient();
        using var anonymousResponse = await anonymous.GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, withTokenResponse.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);
    }

    [Fact]
    [Trait("AC", "DOC-02")]
    public async Task Outside_Development_lock_still_needs_a_token()
    {
        using var factory = ProductionFactory();
        using var client = factory.CreateClient();

        using var response = await client.PostAsync(CardRequest.LockRoute, content: null);

        await response.IsProblemAsync(HttpStatusCode.Unauthorized, "Unauthorized");
    }

    /// <summary>
    /// The Production environment loads no <c>appsettings.Development.json</c>, so the settings it would get from
    /// real configuration are supplied here.
    /// </summary>
    private static ApiFactory ProductionFactory() => new(new Dictionary<string, string?>
    {
        ["Authentication:Authority"] = "https://idp.example.com",
        ["Authentication:Audience"] = TestTokenIssuer.Audience,
        ["Tokenisation:BaseUrl"] = "https://tokenisation.example.com/",
        ["CardPlatform:BaseUrl"] = "https://card-platform.example.com/",
    })
    {
        EnvironmentName = "Production",
    };
}
