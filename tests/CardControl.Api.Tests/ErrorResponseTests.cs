using System.Net;
using CardControl.Api.Tests.TestSupport;

namespace CardControl.Api.Tests;

/// <summary>
/// Every error response, including 401 and 403, is the same RFC 9457 Problem Details shape (design §2,
/// acceptance criterion ERR-01). Each later step adds the error codes it introduces.
/// </summary>
public class ErrorResponseTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Theory]
    [Trait("AC", "ERR-01")]
    [InlineData(null, "/v1/cards/lock", HttpStatusCode.Unauthorized, "Unauthorized")]
    [InlineData(null, "/v1/cards/unlock", HttpStatusCode.Unauthorized, "Unauthorized")]
    [InlineData("invalid", "/v1/cards/lock", HttpStatusCode.Unauthorized, "Unauthorized")]
    [InlineData("no-role", "/v1/cards/lock", HttpStatusCode.Forbidden, "Forbidden")]
    [InlineData("no-role", "/v1/cards/unlock", HttpStatusCode.Forbidden, "Forbidden")]
    public async Task Auth_errors_are_problem_details_with_a_code_and_a_trace_id(
        string? token, string route, HttpStatusCode status, string code)
    {
        var bearer = token switch
        {
            null => null,
            "invalid" => "not.a.jwt",
            "no-role" => factory.Tokens.Create(new TokenSpec { Roles = null }),
            _ => throw new ArgumentOutOfRangeException(nameof(token), token, "Unknown test scenario."),
        };
        using var client = factory.CreateClientWithToken(bearer);

        var response = await client.PostAsync(route, content: null);

        await response.IsProblemAsync(status, code);
    }
}
