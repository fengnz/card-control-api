using System.Security.Claims;
using System.Text;
using System.Text.Json;
using CardControl.Api.Cards;
using CardControl.Api.Endpoints;
using CardControl.Api.Errors;
using CardControl.Api.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Primitives;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace CardControl.Api.UnitTests;

/// <summary>
/// What the lock and unlock handler does around the service (design §3 and §4.4): who the partner is, what the
/// service is given, and which failures are recorded as security events. The service and the security events are
/// substitutes and the request is a bare <see cref="HttpContext"/>, so no host is started.
/// </summary>
public class CardEndpointsTests
{
    private const string Partner = "partner-app";
    private const string User = "jane.smith@acme.example";

    private readonly ICardActionService _service = Substitute.For<ICardActionService>();
    private readonly ISecurityEvents _events = Substitute.For<ISecurityEvents>();

    /// <summary>A request with a well-formed header and body, from a partner whose token carries <paramref name="azp"/>.</summary>
    private static HttpContext Context(string azp = Partner, string[]? initiatingUser = null)
    {
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(PartnerClaims.AuthorizedParty, azp)], authenticationType: "test")),
        };
        context.Request.Method = "POST";
        context.Request.ContentType = "application/json";
        context.Request.Headers[CardActionInputReader.InitiatingUserHeader] = new StringValues(initiatingUser ?? ["  " + User + "  "]);
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new { corporateId = "CORP-1001", encryptedPan = "a.b.c.d.e" })));
        return context;
    }

    private Task<IResult> HandleAsync(HttpContext context, CardAction action = CardAction.Lock, CancellationToken cancellationToken = default) =>
        CardEndpoints.HandleAsync(action, context, _service, _events, cancellationToken);

    [Fact]
    [Trait("AC", "OPS-01")]
    public async Task HandleAsync_Success_ReturnsOkWithTheSummaryAndRecordsNothing()
    {
        var summary = new CardSummary("Locked", "411111******1111", DateTimeOffset.UnixEpoch);
        _service.ExecuteAsync(default, default!, default!, default).ReturnsForAnyArgs(summary);

        var result = await HandleAsync(Context());

        Assert.Same(summary, Assert.IsType<Ok<CardSummary>>(result).Value);
        _events.DidNotReceiveWithAnyArgs().Rejected(default!, default!, default!, default);
    }

    [Theory]
    [Trait("AC", "OPS-02")]
    [InlineData(CardAction.Lock)]
    [InlineData(CardAction.Unlock)]
    public async Task HandleAsync_Action_IsPassedToTheService(CardAction action)
    {
        await HandleAsync(Context(), action);

        await _service.Received(1).ExecuteAsync(action, Arg.Any<CardActionInput>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    [Trait("AC", "AUD-01")]
    public async Task HandleAsync_Request_GivesTheServiceTheCheckedInputThePartnerFromTheTokenAndTheCancellationToken()
    {
        using var cancellation = new CancellationTokenSource();

        // The partner is the token's azp. Nothing in the request can name another one.
        await HandleAsync(Context(azp: "partner-from-the-token"), cancellationToken: cancellation.Token);

        await _service.Received(1).ExecuteAsync(
            CardAction.Lock,
            new CardActionInput(User, "CORP-1001", "a.b.c.d.e"),
            "partner-from-the-token",
            cancellation.Token);
    }

    [Fact]
    [Trait("AC", "AUD-02")]
    public async Task HandleAsync_ServiceRejectsTheRequest_RecordsOneSecurityEventWithTheInputAndRethrows()
    {
        var context = Context();
        var rejection = new ApiException(StatusCodes.Status403Forbidden, ErrorCodes.CorporateNotEnabled, "title", isRejection: true);
        _service.ExecuteAsync(default, default!, default!, default).ThrowsAsyncForAnyArgs(rejection);

        var thrown = await Assert.ThrowsAsync<ApiException>(() => HandleAsync(context));

        Assert.Same(rejection, thrown);
        _events.Received(1).Rejected(context, Partner, rejection, new CardActionInput(User, "CORP-1001", "a.b.c.d.e"));
    }

    [Fact]
    [Trait("AC", "AUD-02")]
    public async Task HandleAsync_InvalidInput_RecordsTheRejectionWithoutInputAndTheServiceIsNeverCalled()
    {
        var context = Context(initiatingUser: []);

        var thrown = await Assert.ThrowsAsync<ApiException>(() => HandleAsync(context));

        Assert.Equal(ErrorCodes.InvalidRequest, thrown.Code);
        // Validation failed, so there is no input to log: nothing the caller sent can be trusted.
        _events.Received(1).Rejected(context, Partner, thrown, null);
        await _service.DidNotReceiveWithAnyArgs().ExecuteAsync(default, default!, default!, default);
    }

    [Fact]
    [Trait("AC", "AUD-02")]
    public async Task HandleAsync_FailureThatCameFromADownstreamService_IsNotRecordedAsARejection()
    {
        var refusal = CardErrors.AlreadyLocked();
        _service.ExecuteAsync(default, default!, default!, default).ThrowsAsyncForAnyArgs(refusal);

        var thrown = await Assert.ThrowsAsync<ApiException>(() => HandleAsync(Context()));

        Assert.Same(refusal, thrown);
        // The card platform recorded that attempt in its own audit trail (design §4.4).
        _events.DidNotReceiveWithAnyArgs().Rejected(default!, default!, default!, default);
    }

    [Fact]
    [Trait("AC", "AUD-02")]
    public async Task HandleAsync_UnexpectedException_IsNotRecordedAndPropagates()
    {
        var failure = new InvalidOperationException("a bug");
        _service.ExecuteAsync(default, default!, default!, default).ThrowsAsyncForAnyArgs(failure);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => HandleAsync(Context()));

        Assert.Same(failure, thrown);
        _events.DidNotReceiveWithAnyArgs().Rejected(default!, default!, default!, default);
    }
}
