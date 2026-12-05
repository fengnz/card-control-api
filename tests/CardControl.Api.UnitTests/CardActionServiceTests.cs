using CardControl.Api.Cards;
using CardControl.Api.Downstream;
using CardControl.Api.Entitlement;
using CardControl.Api.Errors;
using CardControl.Api.Security.Jwe;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace CardControl.Api.UnitTests;

/// <summary>
/// The order of the steps in design §3, and what each step is given, with substitutes for everything the service
/// calls (design D24): which step stops the request, and what is never reached once one does. The integration tests
/// show the same rules through the whole host; these show them one at a time and without a host.
/// </summary>
public class CardActionServiceTests
{
    private const string Partner = "partner-app";
    private const string Corporate = "CORP-1001";
    private const string User = "jane.smith@acme.example";
    private const string Jwe = "the.encrypted.pan.as.sent.by-the-partner";
    private const string Digits = "4111111111111111";
    private const string CardToken = "ctok_unit_test";

    private static readonly Pan CardNumber = new(Digits);
    private static readonly DateTimeOffset ReadAt = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ChangedAt = new(2026, 2, 2, 0, 0, 0, TimeSpan.Zero);

    private readonly IEntitlementPolicy _entitlement = Substitute.For<IEntitlementPolicy>();
    private readonly IJweDecryptor _decryptor = Substitute.For<IJweDecryptor>();
    private readonly ITokenisationClient _tokenisation = Substitute.For<ITokenisationClient>();
    private readonly ICardPlatformClient _cardPlatform = Substitute.For<ICardPlatformClient>();
    private readonly TestLogCapture _logs = new();
    private readonly CardActionService _service;

    public CardActionServiceTests()
    {
        // Every step succeeds unless a test says otherwise.
        _decryptor.Decrypt(Jwe).Returns(CardNumber);
        _tokenisation.TokeniseAsync(CardNumber, Arg.Any<DownstreamBudget>()).Returns(CardToken);
        _cardPlatform.GetAsync(CardToken, Arg.Any<DownstreamBudget>())
            .Returns(new CardPlatformCard("Active", "read-masked", ReadAt, Corporate));
        _cardPlatform.ChangeAsync(Arg.Any<CardAction>(), CardToken, User, Partner, Arg.Any<DownstreamBudget>())
            .Returns(new CardPlatformCard("Locked", "changed-masked", ChangedAt, Corporate));

        _service = new CardActionService(
            _entitlement,
            _decryptor,
            _tokenisation,
            _cardPlatform,
            Options.Create(new DownstreamSettings()),
            new LoggerFactory([_logs]).CreateLogger<CardActionService>());
    }

    private static CardActionInput Input(string encryptedPan = Jwe) => new(User, Corporate, encryptedPan);

    private Task<CardSummary> ExecuteAsync(
        CardAction action = CardAction.Lock, CardActionInput? input = null, CancellationToken cancellationToken = default) =>
        _service.ExecuteAsync(action, input ?? Input(), Partner, cancellationToken);

    private static ApiException Rejection(string code) =>
        new(StatusCodes.Status400BadRequest, code, "title", isRejection: true);

    /// <summary>What was done after the step that stopped the request: nothing.</summary>
    private void AssertNeverReached(bool decrypt = true, bool tokenise = true, bool read = true, bool change = true)
    {
        if (decrypt)
            _decryptor.DidNotReceiveWithAnyArgs().Decrypt(default!);
        if (tokenise)
            _tokenisation.DidNotReceiveWithAnyArgs().TokeniseAsync(default!, default!);
        if (read)
            _cardPlatform.DidNotReceiveWithAnyArgs().GetAsync(default!, default!);
        if (change)
            _cardPlatform.DidNotReceiveWithAnyArgs().ChangeAsync(default, default!, default!, default!, default!);
    }

    // ---- The order of the steps ----

    [Fact]
    [Trait("AC", "OPS-01")]
    [Trait("AC", "ENT-01")]
    [Trait("AC", "ENT-03")]
    public async Task ExecuteAsync_Lock_RunsEveryStepInTheOrderOfDesignSection3()
    {
        await ExecuteAsync();

        Received.InOrder(() =>
        {
            _entitlement.EnsureEnabled(Partner, Corporate);
            _decryptor.Decrypt(Jwe);
            _tokenisation.TokeniseAsync(CardNumber, Arg.Any<DownstreamBudget>());
            _cardPlatform.GetAsync(CardToken, Arg.Any<DownstreamBudget>());
            _entitlement.EnsureOwns(Corporate, Corporate);
            _cardPlatform.ChangeAsync(CardAction.Lock, CardToken, User, Partner, Arg.Any<DownstreamBudget>());
        });
    }

    [Fact]
    [Trait("AC", "OPS-01")]
    public async Task ExecuteAsync_Success_ReturnsTheSummaryOfTheChangedCardAndNothingElse()
    {
        var summary = await ExecuteAsync();

        // Taken from the answer to the change, not from the earlier read of the card.
        Assert.Equal(new CardSummary("Locked", "changed-masked", ChangedAt), summary);
    }

    [Fact]
    [Trait("AC", "ENT-03")]
    public async Task ExecuteAsync_OwnershipCheckUsesTheCorporateTheCardPlatformGaveAndTheOneTheRequestNamed()
    {
        _cardPlatform.GetAsync(CardToken, Arg.Any<DownstreamBudget>())
            .Returns(new CardPlatformCard("Active", "m", ReadAt, "CORP-2002"));

        await ExecuteAsync();

        _entitlement.Received(1).EnsureOwns("CORP-2002", Corporate);
    }

    // ---- Each step that can stop the request, and what is never reached ----

    [Fact]
    [Trait("AC", "ENT-01")]
    public async Task ExecuteAsync_CorporateNotEnabled_ThrowsItAndNothingAfterTheAllowListIsReached()
    {
        var refusal = Rejection(ErrorCodes.CorporateNotEnabled);
        _entitlement.When(e => e.EnsureEnabled(Partner, Corporate)).Throw(refusal);

        var thrown = await Assert.ThrowsAsync<ApiException>(() => ExecuteAsync());

        Assert.Same(refusal, thrown);
        // Not even the decryption: the allow-list needs no card data and runs first (design §3, D5).
        AssertNeverReached();
    }

    [Fact]
    [Trait("AC", "JWE-02")]
    public async Task ExecuteAsync_EncryptedPanCantBeDecrypted_ThrowsItAndNeitherTheTokeniserNorTheCardPlatformIsReached()
    {
        var refusal = Rejection(ErrorCodes.InvalidEncryptedPan);
        _decryptor.Decrypt(Jwe).Throws(refusal);

        var thrown = await Assert.ThrowsAsync<ApiException>(() => ExecuteAsync());

        Assert.Same(refusal, thrown);
        AssertNeverReached(decrypt: false);
    }

    [Theory]
    [Trait("AC", "JWE-03")]
    [InlineData("")]
    [InlineData("12345678901")]
    [InlineData("12345678901234567890")]
    [InlineData("4111 1111 1111 1111")]
    [InlineData("4111-1111-1111-1111")]
    [InlineData(" 4111111111111111")]
    [InlineData("4111111111111111\n")]
    [InlineData("411111111111111a")]
    public async Task ExecuteAsync_DecryptedValueIsNotACardNumber_ThrowsInvalidPanAndNothingIsSentOn(string decrypted)
    {
        _decryptor.Decrypt(Jwe).Returns(new Pan(decrypted));

        var thrown = await Assert.ThrowsAsync<ApiException>(() => ExecuteAsync());

        Assert.Equal(ErrorCodes.InvalidPan, thrown.Code);
        Assert.True(thrown.IsRejection);
        // The value never leaves the process: the tokeniser is the only service that may see a PAN, and not this one.
        AssertNeverReached(decrypt: false);
    }

    [Fact]
    [Trait("AC", "JWE-04")]
    public async Task ExecuteAsync_TokeniserRefusesTheNumber_ThrowsItAndTheCardPlatformIsNotReached()
    {
        var refusal = CardErrors.InvalidPan();
        _tokenisation.TokeniseAsync(CardNumber, Arg.Any<DownstreamBudget>()).ThrowsAsync(refusal);

        var thrown = await Assert.ThrowsAsync<ApiException>(() => ExecuteAsync());

        Assert.Same(refusal, thrown);
        AssertNeverReached(decrypt: false, tokenise: false);
    }

    [Fact]
    [Trait("AC", "ENT-03")]
    [Trait("AC", "ENT-04")]
    public async Task ExecuteAsync_CardDoesNotBelongToTheCorporate_ThrowsNotFoundAndTheChangeIsNeverSent()
    {
        var refusal = CardErrors.NotFound();
        _entitlement.When(e => e.EnsureOwns(Corporate, Corporate)).Throw(refusal);

        var thrown = await Assert.ThrowsAsync<ApiException>(() => ExecuteAsync());

        Assert.Same(refusal, thrown);
        // The card was read, because the check needs it, and then left alone.
        await _cardPlatform.Received(1).GetAsync(CardToken, Arg.Any<DownstreamBudget>());
        AssertNeverReached(decrypt: false, tokenise: false, read: false);
    }

    [Fact]
    [Trait("AC", "OPS-03")]
    public async Task ExecuteAsync_CardPlatformRefusesTheChange_ThrowsItUnchangedAndLogsNoSuccess()
    {
        var refusal = CardErrors.AlreadyLocked();
        _cardPlatform.ChangeAsync(Arg.Any<CardAction>(), CardToken, User, Partner, Arg.Any<DownstreamBudget>()).ThrowsAsync(refusal);

        var thrown = await Assert.ThrowsAsync<ApiException>(() => ExecuteAsync());

        Assert.Same(refusal, thrown);
        Assert.Empty(_logs.Entries);
    }

    // ---- What the change is given ----

    [Theory]
    [Trait("AC", "AUD-01")]
    [Trait("AC", "OPS-02")]
    [InlineData(CardAction.Lock)]
    [InlineData(CardAction.Unlock)]
    public async Task ExecuteAsync_LockOrUnlock_SendsTheActionTheTokenTheInitiatingUserAndThePartnerAsChannel(CardAction action)
    {
        _cardPlatform.ChangeAsync(action, CardToken, User, Partner, Arg.Any<DownstreamBudget>())
            .Returns(new CardPlatformCard("Whatever", "m", ChangedAt));

        await ExecuteAsync(action);

        await _cardPlatform.Received(1).ChangeAsync(action, CardToken, User, Partner, Arg.Any<DownstreamBudget>());
    }

    [Fact]
    [Trait("AC", "AUD-01")]
    public async Task ExecuteAsync_Channel_IsThePartnerAndNotAnythingTheCallerSent()
    {
        var input = new CardActionInput("someone.claiming.to.be.another.partner", Corporate, Jwe);
        _cardPlatform.ChangeAsync(CardAction.Lock, CardToken, input.InitiatingUser, Partner, Arg.Any<DownstreamBudget>())
            .Returns(new CardPlatformCard("Locked", "m", ChangedAt));

        await ExecuteAsync(input: input);

        await _cardPlatform.Received(1)
            .ChangeAsync(CardAction.Lock, CardToken, "someone.claiming.to.be.another.partner", Partner, Arg.Any<DownstreamBudget>());
    }

    // ---- One budget for the whole request (DS-08) ----

    [Fact]
    [Trait("AC", "DS-08")]
    public async Task ExecuteAsync_AllThreeDownstreamCalls_ShareOneBudget()
    {
        var budgets = new List<DownstreamBudget>();
        _tokenisation.TokeniseAsync(CardNumber, Arg.Do<DownstreamBudget>(budgets.Add)).Returns(CardToken);
        _cardPlatform.GetAsync(CardToken, Arg.Do<DownstreamBudget>(budgets.Add))
            .Returns(new CardPlatformCard("Active", "m", ReadAt, Corporate));
        _cardPlatform.ChangeAsync(Arg.Any<CardAction>(), CardToken, User, Partner, Arg.Do<DownstreamBudget>(budgets.Add))
            .Returns(new CardPlatformCard("Locked", "m", ChangedAt));

        await ExecuteAsync();

        Assert.Equal(3, budgets.Count);
        Assert.All(budgets, budget => Assert.Same(budgets[0], budget));
    }

    [Fact]
    [Trait("AC", "DS-08")]
    public async Task ExecuteAsync_PartnerGoesAway_TheBudgetOfTheLaterCallsSaysTheCallerLeft()
    {
        using var partner = new CancellationTokenSource();
        DownstreamBudget? seenByTheRead = null;
        _tokenisation.TokeniseAsync(CardNumber, Arg.Any<DownstreamBudget>()).Returns(_ =>
        {
            partner.Cancel();
            return CardToken;
        });
        _cardPlatform.GetAsync(CardToken, Arg.Do<DownstreamBudget>(budget => seenByTheRead = budget))
            .Returns(new CardPlatformCard("Active", "m", ReadAt, Corporate));

        await ExecuteAsync(cancellationToken: partner.Token);

        Assert.NotNull(seenByTheRead);
        Assert.True(seenByTheRead.CallerLeft, "the request's cancellation must end the downstream calls");
    }

    // ---- The PAN ----

    [Fact]
    [Trait("AC", "PAN-01")]
    public async Task ExecuteAsync_Pan_IsGivenToTheTokeniserAndToNobodyElse()
    {
        await ExecuteAsync();

        var others = _entitlement.ReceivedCalls().Concat(_cardPlatform.ReceivedCalls());
        Assert.DoesNotContain(others, call => call.GetArguments().Any(argument => argument is Pan || argument is string text && text.Contains(Digits)));
        await _tokenisation.Received(1).TokeniseAsync(CardNumber, Arg.Any<DownstreamBudget>());
    }

    [Fact]
    [Trait("AC", "PAN-01")]
    [Trait("AC", "AUD-03")]
    public async Task ExecuteAsync_Success_LogsOneInformationWithTheCardTokenAndNotTheUserThePanOrTheJwe()
    {
        await ExecuteAsync();

        var entry = Assert.Single(_logs.Entries);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Contains(CardToken, entry.Message);
        Assert.Contains(Partner, entry.Message);
        Assert.Contains(Corporate, entry.Message);
        // The card platform's audit trail records who made the change; the log doesn't keep a copy (D30).
        Assert.DoesNotContain(User, entry.Everything);
        LeakScan.AssertNone(_logs.Entries, Secrets);
    }

    private static readonly Secret[] Secrets = [Secret.Pan(Digits), Secret.Pan("4111 1111 1111 1111"), Secret.Jwe(Jwe)];

    /// <summary>
    /// PAN-01 at this layer: whichever step ends the request, nothing the service logs and nothing it throws, taken
    /// whole (message, structured values, exception), shows the number or the JWE.
    /// </summary>
    [Theory]
    [Trait("AC", "PAN-01")]
    [InlineData("lock succeeds", true)]
    [InlineData("unlock succeeds", true)]
    [InlineData("the corporate is not enabled", false)]
    [InlineData("the JWE can't be decrypted", false)]
    [InlineData("the value is not a card number", false)]
    [InlineData("the tokeniser refuses the number", false)]
    [InlineData("the tokeniser is unavailable", false)]
    [InlineData("the card is not found", false)]
    [InlineData("the card belongs to another corporate", false)]
    [InlineData("the card platform says it is already locked", false)]
    [InlineData("the card platform says it is cancelled", false)]
    [InlineData("the card platform fails", false)]
    [InlineData("something unexpected is thrown", false)]
    public async Task ExecuteAsync_EveryOutcome_ShowsNeitherThePanNorTheJwe(string outcome, bool succeeds)
    {
        switch (outcome)
        {
            case "the corporate is not enabled":
                _entitlement.When(e => e.EnsureEnabled(Partner, Corporate)).Throw(Rejection(ErrorCodes.CorporateNotEnabled));
                break;
            case "the JWE can't be decrypted":
                _decryptor.Decrypt(Jwe).Throws(Rejection(ErrorCodes.InvalidEncryptedPan));
                break;
            case "the value is not a card number":
                _decryptor.Decrypt(Jwe).Returns(new Pan("4111 1111 1111 1111"));
                break;
            case "the tokeniser refuses the number":
                _tokenisation.TokeniseAsync(CardNumber, Arg.Any<DownstreamBudget>()).ThrowsAsync(CardErrors.InvalidPan());
                break;
            case "the tokeniser is unavailable":
                _tokenisation.TokeniseAsync(CardNumber, Arg.Any<DownstreamBudget>()).ThrowsAsync(DownstreamFailures.Unavailable());
                break;
            case "the card is not found":
                _cardPlatform.GetAsync(CardToken, Arg.Any<DownstreamBudget>()).ThrowsAsync(CardErrors.NotFound());
                break;
            case "the card belongs to another corporate":
                _entitlement.When(e => e.EnsureOwns(Corporate, Corporate)).Throw(CardErrors.NotFound());
                break;
            case "the card platform says it is already locked":
                _cardPlatform.ChangeAsync(default, default!, default!, default!, default!).ThrowsAsyncForAnyArgs(CardErrors.AlreadyLocked());
                break;
            case "the card platform says it is cancelled":
                _cardPlatform.ChangeAsync(default, default!, default!, default!, default!).ThrowsAsyncForAnyArgs(CardErrors.Cancelled());
                break;
            case "the card platform fails":
                _cardPlatform.ChangeAsync(default, default!, default!, default!, default!).ThrowsAsyncForAnyArgs(DownstreamFailures.Unexpected());
                break;
            case "something unexpected is thrown":
                _cardPlatform.ChangeAsync(default, default!, default!, default!, default!)
                    .ThrowsAsyncForAnyArgs(new InvalidOperationException("something broke inside"));
                break;
        }

        var failure = await Record.ExceptionAsync(() => ExecuteAsync(outcome == "unlock succeeds" ? CardAction.Unlock : CardAction.Lock));

        // Not vacuous: the outcome is the one that was set up.
        Assert.Equal(succeeds, failure is null);
        LeakScan.AssertNone(_logs.Entries, Secrets, ("the error that was thrown", failure?.ToString() ?? ""));
    }
}
