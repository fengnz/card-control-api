using System.Net;
using System.Security.Cryptography;
using CardControl.Api.IntegrationTests.TestSupport;
using Microsoft.IdentityModel.Tokens;

namespace CardControl.Api.IntegrationTests;

/// <summary>
/// Partner authentication and authorisation (design §4.1, acceptance criteria AUTH-01 to AUTH-08).
/// </summary>
/// <remarks>
/// <c>/v1/cards/lock</c> and <c>/unlock</c> carry no authorization attribute, so a rejection here also shows
/// the fallback policy is protecting them. A rejected request never reaches a downstream service.
/// </remarks>
public class AuthTests : IClassFixture<ApiFactory>
{
    private const string LockRoute = CardRequest.LockRoute;
    private const string UnlockRoute = CardRequest.UnlockRoute;

    private readonly ApiFactory _factory;

    public AuthTests(ApiFactory factory)
    {
        _factory = factory;
        _factory.Downstream.Reset();
    }

    private TestTokenIssuer Tokens => _factory.Tokens;

    // ---- AUTH-01: no token ----

    [Theory]
    [Trait("AC", "AUTH-01")]
    [InlineData(LockRoute)]
    [InlineData(UnlockRoute)]
    public async Task Request_without_a_token_is_rejected_with_401(string route)
    {
        using var client = _factory.CreateClientWithToken(null);

        var response = await client.PostAsync(route, content: null);

        await response.IsProblemAsync(HttpStatusCode.Unauthorized, "Unauthorized");
        Assert.Equal("Bearer", response.Headers.WwwAuthenticate.Single().ToString());
        AssertNothingSentDownstream();
    }

    [Fact]
    [Trait("AC", "AUTH-01")]
    public async Task Request_with_a_non_bearer_scheme_is_rejected_with_401()
    {
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Basic dXNlcjpwYXNz");

        var response = await client.PostAsync(LockRoute, content: null);

        await response.IsProblemAsync(HttpStatusCode.Unauthorized, "Unauthorized");
        AssertNothingSentDownstream();
    }

    // ---- AUTH-02, AUTH-03, AUTH-04: tokens that must be rejected ----

    [Theory]
    [Trait("AC", "AUTH-02")]
    [InlineData("not-a-jwt")]
    [InlineData("signed-with-an-unknown-key")]
    [InlineData("signed-with-another-key-but-the-trusted-key-id")]
    [InlineData("alg-none")]
    [InlineData("rs384-signed-with-the-trusted-key")]
    [InlineData("hs256")]
    [Trait("AC", "AUTH-03")]
    [InlineData("wrong-issuer")]
    [InlineData("wrong-audience")]
    [Trait("AC", "AUTH-04")]
    [InlineData("expired-60-seconds-ago")]
    public async Task Invalid_token_is_rejected_with_401(string scenario)
    {
        using var client = _factory.CreateClientWithToken(TokenFor(scenario));

        var response = await client.PostAsync(LockRoute, content: null);

        var body = await response.IsProblemAsync(HttpStatusCode.Unauthorized, "Unauthorized");
        Assert.Equal("Bearer error=\"invalid_token\"", response.Headers.WwwAuthenticate.Single().ToString());
        Assert.DoesNotContain("IDX", body); // no validation detail leaks to the partner
        AssertNothingSentDownstream();
    }

    // ---- AUTH-05: clock skew ----

    [Fact]
    [Trait("AC", "AUTH-05")]
    public async Task Token_that_expired_inside_the_30_second_skew_is_accepted()
    {
        var token = new TokenSpec { ExpiresIn = TimeSpan.FromSeconds(-10) };

        using var response = await _factory.SendAsync(_factory.RequestFor(TestPans.CorporateOneActive), token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // ---- AUTH-06, AUTH-07: valid token, but not allowed ----

    [Theory]
    [Trait("AC", "AUTH-06")]
    [InlineData("no-roles", LockRoute)]
    [InlineData("no-roles", UnlockRoute)]
    [InlineData("other-role", LockRoute)]
    [InlineData("empty-roles", LockRoute)]
    [Trait("AC", "AUTH-07")]
    [InlineData("no-azp", LockRoute)]
    [InlineData("no-azp", UnlockRoute)]
    [InlineData("blank-azp", LockRoute)]
    public async Task Valid_token_without_the_role_or_the_partner_is_rejected_with_403(string scenario, string route)
    {
        using var client = _factory.CreateClientWithToken(TokenFor(scenario));

        var response = await client.PostAsync(route, content: null);

        await response.IsProblemAsync(HttpStatusCode.Forbidden, "Forbidden");
        AssertNothingSentDownstream();
    }

    // ---- AUTH-08: the one anonymous route ----

    [Fact]
    [Trait("AC", "AUTH-08")]
    public async Task Healthz_answers_without_a_token()
    {
        using var client = _factory.CreateClientWithToken(null);

        var response = await client.GetAsync("/healthz");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private void AssertNothingSentDownstream() =>
        Assert.True(_factory.Downstream.Requests.Count == 0, "A rejected request reached a downstream service.");

    private string TokenFor(string scenario) => scenario switch
    {
        "not-a-jwt" => "not.a.jwt",

        "signed-with-an-unknown-key" => Tokens.Create(new TokenSpec
        {
            Credentials = new SigningCredentials(TestTokenIssuer.CreateKey("some-other-key"), SecurityAlgorithms.RsaSha256),
        }),
        "signed-with-another-key-but-the-trusted-key-id" => Tokens.Create(new TokenSpec
        {
            Credentials = new SigningCredentials(TestTokenIssuer.CreateKey(TestTokenIssuer.KeyId), SecurityAlgorithms.RsaSha256),
        }),
        "alg-none" => Tokens.CreateUnsigned(),
        // Right key, wrong algorithm: only RS256 is accepted.
        "rs384-signed-with-the-trusted-key" => Tokens.Create(new TokenSpec
        {
            Credentials = new SigningCredentials(Tokens.SigningKey, SecurityAlgorithms.RsaSha384),
        }),
        "hs256" => Tokens.Create(new TokenSpec
        {
            Credentials = new SigningCredentials(
                new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)) { KeyId = TestTokenIssuer.KeyId },
                SecurityAlgorithms.HmacSha256),
        }),

        "wrong-issuer" => Tokens.Create(new TokenSpec { Issuer = "http://evil.example" }),
        "wrong-audience" => Tokens.Create(new TokenSpec { Audience = "api://other-api" }),
        "expired-60-seconds-ago" => Tokens.Create(new TokenSpec { ExpiresIn = TimeSpan.FromSeconds(-60) }),

        "no-roles" => Tokens.Create(new TokenSpec { Roles = null }),
        "empty-roles" => Tokens.Create(new TokenSpec { Roles = [] }),
        "other-role" => Tokens.Create(new TokenSpec { Roles = ["CardControl.Read"] }),
        "no-azp" => Tokens.Create(new TokenSpec { AuthorizedParty = null }),
        "blank-azp" => Tokens.Create(new TokenSpec { AuthorizedParty = "  " }),

        _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Unknown test scenario."),
    };
}
