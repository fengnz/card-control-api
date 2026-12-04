using System.Net;
using System.Text.Json;
using CardControl.Api.Cards;
using CardControl.Api.Downstream;
using CardControl.Api.Errors;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace CardControl.Api.UnitTests;

/// <summary>
/// What the tokenisation client asks of <see cref="IDownstreamCaller"/> (design §5): the call it describes, how it
/// reads an answer, and the request it sends. The caller is a substitute, so the retry and timeout rules aren't run
/// here; <c>DownstreamCallerTests</c> covers those, and the integration tests cover the two together.
/// </summary>
public class TokenisationClientTests
{
    private const string Digits = "4111111111111111";
    private static readonly Pan CardNumber = new(Digits);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(7);

    private readonly IDownstreamCaller _caller = Substitute.For<IDownstreamCaller>();
    private readonly RecordingHandler _network = new();
    private readonly TokenisationClient _client;

    private DownstreamCall? _call;
    private DownstreamBudget? _budget;
    private Func<TokenisationClient.TokeniseResponse, bool>? _isComplete;

    public TokenisationClientTests()
    {
        _caller.SendAsync(
                Arg.Do<DownstreamCall>(call => _call = call),
                Arg.Do<DownstreamBudget>(budget => _budget = budget),
                Arg.Do<Func<TokenisationClient.TokeniseResponse, bool>>(isComplete => _isComplete = isComplete))
            .Returns(new TokenisationClient.TokeniseResponse("ctok_from_the_tokeniser"));

        _client = new TokenisationClient(
            new HttpClient(_network) { BaseAddress = new Uri("http://tokeniser.test/") },
            _caller,
            Options.Create(new TokenisationSettings { Timeout = Timeout }));
    }

    private async Task<DownstreamCall> TokeniseAsync(DownstreamBudget? budget = null)
    {
        using var ownBudget = budget is null ? new DownstreamBudget(CancellationToken.None, TimeSpan.FromMinutes(1)) : null;
        await _client.TokeniseAsync(CardNumber, budget ?? ownBudget!);
        return _call!;
    }

    [Fact]
    [Trait("AC", "JWE-04")]
    public async Task TokeniseAsync_Pan_ReturnsTheCardTokenOfTheAnswer()
    {
        using var budget = new DownstreamBudget(CancellationToken.None, TimeSpan.FromMinutes(1));

        var token = await _client.TokeniseAsync(CardNumber, budget);

        Assert.Equal("ctok_from_the_tokeniser", token);
    }

    [Fact]
    [Trait("AC", "DS-03")]
    public async Task TokeniseAsync_Call_IsIdempotentBecauseTheSamePanAlwaysGetsTheSameToken()
    {
        var call = await TokeniseAsync();

        Assert.True(call.Idempotent);
        Assert.False(call.OutcomeUnknownOnTimeout);
        Assert.Equal("tokenisation", call.Service);
        Assert.Equal("tokenise", call.Operation);
    }

    [Fact]
    [Trait("AC", "DS-04")]
    public async Task TokeniseAsync_AttemptTimeout_IsTheOneInTheSettings()
    {
        var call = await TokeniseAsync();

        Assert.Equal(Timeout, call.AttemptTimeout);
    }

    [Fact]
    [Trait("AC", "DS-08")]
    public async Task TokeniseAsync_Budget_IsTheOneTheCallerGave()
    {
        using var budget = new DownstreamBudget(CancellationToken.None, TimeSpan.FromMinutes(1));

        await _client.TokeniseAsync(CardNumber, budget);

        Assert.Same(budget, _budget);
    }

    [Fact]
    [Trait("AC", "DS-09")]
    public async Task TokeniseAsync_RecognisedCodes_AreOnlyInvalidPan()
    {
        var call = await TokeniseAsync();

        Assert.Equal(["InvalidPan"], call.RecognisedCodes);
    }

    [Fact]
    [Trait("AC", "JWE-04")]
    public async Task Recognise_BadRequestInvalidPan_IsTheApisOwnInvalidPanWithNoDetail()
    {
        var call = await TokeniseAsync();

        var error = call.Recognise(HttpStatusCode.BadRequest, "InvalidPan");

        Assert.NotNull(error);
        Assert.Equal(StatusCodes.Status400BadRequest, error.StatusCode);
        Assert.Equal(ErrorCodes.InvalidPan, error.Code);
        Assert.True(error.IsRejection);
        Assert.Null(error.Detail);
    }

    [Theory]
    [Trait("AC", "DS-05")]
    [InlineData(HttpStatusCode.BadRequest, null)]
    [InlineData(HttpStatusCode.BadRequest, "InvalidRequest")]
    [InlineData(HttpStatusCode.InternalServerError, "InvalidPan")]
    [InlineData(HttpStatusCode.NotFound, "InvalidPan")]
    [InlineData(HttpStatusCode.ServiceUnavailable, null)]
    public async Task Recognise_AnyOtherStatusOrCode_IsNotKnown(HttpStatusCode status, string? code)
    {
        var call = await TokeniseAsync();

        Assert.Null(call.Recognise(status, code));
    }

    [Theory]
    [Trait("AC", "DS-05")]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("ctok_ok", true)]
    public async Task IsComplete_AnswerWithoutACardToken_IsRefused(string? cardToken, bool expected)
    {
        await TokeniseAsync();

        Assert.Equal(expected, _isComplete!(new TokenisationClient.TokeniseResponse(cardToken)));
    }

    [Fact]
    [Trait("AC", "JWE-04")]
    public async Task Send_Pan_IsPostedToTokensInTheJsonBodyAndNowhereElse()
    {
        var call = await TokeniseAsync();

        using var response = await call.Send(CancellationToken.None);

        var seen = _network.Last!;
        Assert.Equal(HttpMethod.Post, seen.Method);
        Assert.Equal("http://tokeniser.test/tokens", seen.Uri.AbsoluteUri);
        using var body = JsonDocument.Parse(seen.Body!);
        Assert.Equal(Digits, body.RootElement.GetProperty("pan").GetString());
        Assert.Single(body.RootElement.EnumerateObject());
    }

    [Fact]
    [Trait("AC", "DS-04")]
    public async Task Send_Answer_IsNotReadBeforeTheCallerReadsIt()
    {
        // Only the headers are waited for here, so the caller's timeout and size limit apply to reading the body.
        var content = new TrackingContent();
        _network.Respond = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        var call = await TokeniseAsync();

        using var response = await call.Send(CancellationToken.None);

        Assert.False(content.WasRead);
    }
}
