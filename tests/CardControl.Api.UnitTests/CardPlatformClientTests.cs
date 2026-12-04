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
/// What the card platform client asks of <see cref="IDownstreamCaller"/> (design §5): the two calls it describes, how
/// it reads an answer, and the requests it sends, in particular that every change carries the initiating user and
/// the channel for the audit trail. The caller is a substitute, so the retry and timeout rules aren't run here. The
/// table that maps the platform's refusals is checked in <c>CardPlatformChangeAnswerTests</c>.
/// </summary>
public class CardPlatformClientTests
{
    private const string CardToken = "ctok_unit_test";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(9);

    private readonly IDownstreamCaller _caller = Substitute.For<IDownstreamCaller>();
    private readonly RecordingHandler _network = new();
    private readonly CardPlatformClient _client;

    private DownstreamCall? _call;
    private DownstreamBudget? _budget;
    private Func<CardPlatformCard, bool>? _isComplete;

    public CardPlatformClientTests()
    {
        _caller.SendAsync(
                Arg.Do<DownstreamCall>(call => _call = call),
                Arg.Do<DownstreamBudget>(budget => _budget = budget),
                Arg.Do<Func<CardPlatformCard, bool>>(isComplete => _isComplete = isComplete))
            .Returns(new CardPlatformCard("Active", "411111******1111", DateTimeOffset.UnixEpoch, "CORP-1001"));

        _client = new CardPlatformClient(
            new HttpClient(_network) { BaseAddress = new Uri("http://card-platform.test/") },
            _caller,
            Options.Create(new CardPlatformSettings { Timeout = Timeout }));
    }

    private static DownstreamBudget NewBudget() => new(CancellationToken.None, TimeSpan.FromMinutes(1));

    private async Task<DownstreamCall> GetAsync(string cardToken = CardToken)
    {
        using var budget = NewBudget();
        await _client.GetAsync(cardToken, budget);
        return _call!;
    }

    private async Task<DownstreamCall> ChangeAsync(
        CardAction action = CardAction.Lock, string cardToken = CardToken, string user = "jane.smith@acme.example", string channel = "partner-app")
    {
        using var budget = NewBudget();
        await _client.ChangeAsync(action, cardToken, user, channel, budget);
        return _call!;
    }

    // ---- The read ----

    [Fact]
    [Trait("AC", "ENT-03")]
    public async Task GetAsync_Card_IsReturnedAsTheAnswerGave()
    {
        using var budget = NewBudget();

        var card = await _client.GetAsync(CardToken, budget);

        Assert.Equal("CORP-1001", card.CorporateId);
        Assert.Same(budget, _budget);
    }

    [Fact]
    [Trait("AC", "DS-03")]
    public async Task GetAsync_Call_IsIdempotentAndHasTheTimeoutFromTheSettings()
    {
        var call = await GetAsync();

        Assert.True(call.Idempotent);
        Assert.False(call.OutcomeUnknownOnTimeout);
        Assert.Equal("card platform", call.Service);
        Assert.Equal("get card", call.Operation);
        Assert.Equal(Timeout, call.AttemptTimeout);
    }

    [Theory]
    [Trait("AC", "ENT-05")]
    [InlineData(null)]
    [InlineData("CardNotFound")]
    [InlineData("InvalidRequest")]
    public async Task GetAsync_AnyNotFound_IsTheOneCardNotFoundAnswer(string? code)
    {
        var call = await GetAsync();

        var error = call.Recognise(HttpStatusCode.NotFound, code);

        Assert.NotNull(error);
        Assert.Equal(StatusCodes.Status404NotFound, error.StatusCode);
        Assert.Equal(ErrorCodes.CardNotFound, error.Code);
        Assert.True(error.IsRejection);
    }

    [Theory]
    [Trait("AC", "DS-05")]
    [InlineData(HttpStatusCode.Conflict, "CardAlreadyLocked")]
    [InlineData(HttpStatusCode.UnprocessableEntity, "CardCancelled")]
    [InlineData(HttpStatusCode.BadRequest, "InvalidRequest")]
    [InlineData(HttpStatusCode.InternalServerError, null)]
    [InlineData(HttpStatusCode.ServiceUnavailable, "ServiceUnavailable")]
    public async Task GetAsync_AnyOtherRefusal_IsNotKnown(HttpStatusCode status, string? code)
    {
        var call = await GetAsync();

        Assert.Null(call.Recognise(status, code));
    }

    [Fact]
    [Trait("AC", "ENT-04")]
    public async Task GetAsync_CardWithNoFieldsAtAll_IsACompleteAnswerBecauseNoCorporateIsAnAnswer()
    {
        await GetAsync();

        Assert.True(_isComplete!(new CardPlatformCard(null, null, null, null)));
    }

    [Fact]
    [Trait("AC", "ENT-03")]
    public async Task GetAsync_Send_IsAGetOfTheCardWithAnEscapedToken()
    {
        var call = await GetAsync("ctok/../x y");

        using var response = await call.Send(CancellationToken.None);

        var seen = _network.Last!;
        Assert.Equal(HttpMethod.Get, seen.Method);
        Assert.Equal("http://card-platform.test/cards/ctok%2F..%2Fx%20y", seen.Uri.AbsoluteUri);
        Assert.Null(seen.Body);
    }

    // ---- The change ----

    [Theory]
    [Trait("AC", "OPS-01")]
    [Trait("AC", "OPS-02")]
    [InlineData(CardAction.Lock, "lock card")]
    [InlineData(CardAction.Unlock, "unlock card")]
    public async Task ChangeAsync_Call_IsNeverRetriedAndSaysTheOutcomeIsUnknownOnATimeout(CardAction action, string operation)
    {
        var call = await ChangeAsync(action);

        Assert.False(call.Idempotent);
        Assert.True(call.OutcomeUnknownOnTimeout);
        Assert.Equal("card platform", call.Service);
        Assert.Equal(operation, call.Operation);
        Assert.Equal(Timeout, call.AttemptTimeout);
    }

    [Fact]
    [Trait("AC", "DS-08")]
    public async Task ChangeAsync_Budget_IsTheOneTheCallerGave()
    {
        using var budget = NewBudget();

        await _client.ChangeAsync(CardAction.Lock, CardToken, "jane", "partner-app", budget);

        Assert.Same(budget, _budget);
    }

    [Theory]
    [Trait("AC", "AUD-01")]
    [InlineData(CardAction.Lock, "lock")]
    [InlineData(CardAction.Unlock, "unlock")]
    public async Task ChangeAsync_Send_PostsToTheActionOfTheCardWithTheInitiatingUserAndTheChannel(CardAction action, string path)
    {
        var call = await ChangeAsync(action, "ctok/x y", "jane.smith@acme.example", "partner-app");

        using var response = await call.Send(CancellationToken.None);

        var seen = _network.Last!;
        Assert.Equal(HttpMethod.Post, seen.Method);
        Assert.Equal($"http://card-platform.test/cards/ctok%2Fx%20y/{path}", seen.Uri.AbsoluteUri);
        using var body = JsonDocument.Parse(seen.Body!);
        Assert.Equal(
            new Dictionary<string, string?> { ["initiatingUser"] = "jane.smith@acme.example", ["channel"] = "partner-app" },
            body.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()));
    }

    [Fact]
    [Trait("AC", "DS-04")]
    public async Task ChangeAsync_Send_AnswerIsNotReadBeforeTheCallerReadsIt()
    {
        var content = new TrackingContent();
        _network.Respond = () => new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        var call = await ChangeAsync();

        using var response = await call.Send(CancellationToken.None);

        Assert.False(content.WasRead);
    }

    [Theory]
    [Trait("AC", "OPS-03")]
    [Trait("AC", "OPS-04")]
    [Trait("AC", "OPS-05")]
    [InlineData(HttpStatusCode.Conflict, "CardAlreadyLocked", 409, "CardAlreadyLocked")]
    [InlineData(HttpStatusCode.Conflict, "CardNotLocked", 409, "CardNotLocked")]
    [InlineData(HttpStatusCode.UnprocessableEntity, "CardCancelled", 422, "CardCancelled")]
    public async Task ChangeAsync_Refusals_AreMappedByTheCardPlatformTable(HttpStatusCode status, string code, int expectedStatus, string expectedCode)
    {
        var call = await ChangeAsync();

        var error = call.Recognise(status, code);

        Assert.NotNull(error);
        Assert.Equal(expectedStatus, error.StatusCode);
        Assert.Equal(expectedCode, error.Code);
    }

    [Fact]
    [Trait("AC", "DS-09")]
    public async Task ChangeAsync_RecognisedCodes_AreTheOnesTheCardPlatformIsKnownToSend()
    {
        var call = await ChangeAsync();

        Assert.Equal(
            ["CardAlreadyLocked", "CardCancelled", "CardNotFound", "CardNotLocked", "InvalidRequest", "ServiceUnavailable"],
            call.RecognisedCodes.Order());
    }

    [Theory]
    [Trait("AC", "DS-05")]
    [InlineData("Locked", "411111******1111", true, true)]
    [InlineData(null, "411111******1111", true, false)]
    [InlineData("Locked", null, true, false)]
    [InlineData("Locked", "411111******1111", false, false)]
    public async Task ChangeAsync_AnswerWithoutAStatusAMaskedPanOrATime_IsNotComplete(
        string? status, string? maskedPan, bool hasUpdatedAt, bool expected)
    {
        await ChangeAsync();

        var card = new CardPlatformCard(status, maskedPan, hasUpdatedAt ? DateTimeOffset.UnixEpoch : null);
        Assert.Equal(expected, _isComplete!(card));
    }
}
