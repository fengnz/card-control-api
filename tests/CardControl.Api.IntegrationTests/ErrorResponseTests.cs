using System.Net;
using CardControl.Api.IntegrationTests.TestSupport;
using Microsoft.Extensions.Logging;

namespace CardControl.Api.IntegrationTests;

/// <summary>
/// Every error response, including 401 and 403, is the same RFC 9457 Problem Details shape (design §2,
/// acceptance criterion ERR-01). Each later step adds the error codes it introduces.
/// </summary>
public class ErrorResponseTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public ErrorResponseTests(ApiFactory factory)
    {
        _factory = factory;
        _factory.Downstream.Reset();
    }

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
            "no-role" => _factory.Tokens.Create(new TokenSpec { Roles = null }),
            _ => throw new ArgumentOutOfRangeException(nameof(token), token, "Unknown test scenario."),
        };
        using var client = _factory.CreateClientWithToken(bearer);

        var response = await client.PostAsync(route, content: null);

        await response.IsProblemAsync(status, code);
    }

    [Fact]
    [Trait("AC", "ERR-01")]
    public async Task Invalid_request_is_a_problem_details_response()
    {
        using var response = await _factory.SendAsync(_factory.RequestFor(TestPans.CorporateOneActive) with { CorporateId = null });

        await response.IsProblemAsync(HttpStatusCode.BadRequest, "InvalidRequest");
    }

    [Fact]
    [Trait("AC", "ERR-01")]
    public async Task Undecryptable_pan_is_a_problem_details_response_that_says_nothing_about_why()
    {
        const string garbage = "garbage-that-is-not-a-jwe";

        using var response = await _factory.SendAsync(_factory.RequestFor(TestPans.CorporateOneActive) with { EncryptedPan = garbage });

        var body = await response.IsProblemAsync(HttpStatusCode.BadRequest, "InvalidEncryptedPan");
        Assert.DoesNotContain(garbage, body);
        Assert.Empty(_factory.Downstream.Requests);
    }

    [Fact]
    [Trait("AC", "ERR-01")]
    public async Task Downstream_failure_is_a_problem_details_response_that_does_not_pass_its_body_on()
    {
        const string downstreamDetail = "downstream-internal-detail-that-must-not-leak";
        _factory.Downstream.Respond = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new StringContent(downstreamDetail),
        };

        using var response = await _factory.SendAsync(_factory.RequestFor(TestPans.CorporateOneActive));

        var body = await response.IsProblemAsync(HttpStatusCode.BadGateway, "DownstreamError");
        Assert.DoesNotContain(downstreamDetail, body);
        // Tokenisation failed, so the card platform was never asked to change anything.
        Assert.Equal("/tokens", Assert.Single(_factory.Downstream.Requests).Path);
    }

    [Fact]
    [Trait("AC", "ERR-01")]
    public async Task Unexpected_failure_is_a_problem_details_response_with_no_exception_text()
    {
        const string exceptionText = "exception-text-that-must-not-leak";
        _factory.Downstream.Respond = _ => throw new InvalidOperationException(exceptionText);

        using var response = await _factory.SendAsync(_factory.RequestFor(TestPans.CorporateOneActive));

        var body = await response.IsProblemAsync(HttpStatusCode.InternalServerError, "InternalError");
        Assert.DoesNotContain(exceptionText, body);
        Assert.DoesNotContain("InvalidOperationException", body);
        // The cause is not lost, it is in the log: the framework doesn't log an exception a handler has handled.
        Assert.Contains(
            _factory.Logs.Entries,
            entry => entry.Level == LogLevel.Error && entry.Exception is InvalidOperationException { Message: exceptionText });
    }
}
