using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using CardControl.Api.Downstream;
using CardControl.Api.Errors;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CardControl.Api.UnitTests;

/// <summary>
/// How a downstream call is made and how it fails (design §5): a timeout for each attempt, one budget for all the
/// calls of a request, one retry for a call that is safe to repeat, and every failure an error with fixed text.
/// The "service" is a script of canned answers, so no host and no network are involved. Timeouts are real but short.
/// </summary>
public class DownstreamCallerTests
{
    private const string Pan = "4111111111111111";
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long a test waits for a call that should have ended. A call that never ends because of a bug then fails the
    /// test after seconds, not after the attempt timeouts of <see cref="Long"/>.
    /// </summary>
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(5);

    private readonly TestLogCapture _logs = new();

    private sealed record Thing(string? Name);

    /// <summary>The answers the "service" gives, one for each attempt; the last one repeats. Counts the attempts.</summary>
    private sealed class Script(params Func<CancellationToken, Task<HttpResponseMessage>>[] answers)
    {
        public int Attempts { get; private set; }

        public Task<HttpResponseMessage> Send(CancellationToken cancellationToken) =>
            answers[Math.Min(Attempts++, answers.Length - 1)](cancellationToken);
    }

    // ---- What the "service" can answer ----

    private static Func<CancellationToken, Task<HttpResponseMessage>> Ok(string name = "a thing") =>
        _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { name }) });

    private static Func<CancellationToken, Task<HttpResponseMessage>> Status(HttpStatusCode status) =>
        _ => Task.FromResult(new HttpResponseMessage(status));

    private static Func<CancellationToken, Task<HttpResponseMessage>> Error(HttpStatusCode status, string code, string detail = "") =>
        _ => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent($$"""{"code":"{{code}}","detail":"{{detail}}"}""", Encoding.UTF8, "application/problem+json"),
        });

    private static Func<CancellationToken, Task<HttpResponseMessage>> Body(HttpStatusCode status, string content, string contentType = "application/json") =>
        _ => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(content, Encoding.UTF8, contentType) });

    private static Func<CancellationToken, Task<HttpResponseMessage>> Never { get; } = async cancellationToken =>
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        throw new InvalidOperationException("Unreachable.");
    };

    private static Func<CancellationToken, Task<HttpResponseMessage>> Throws(Exception exception) => _ => throw exception;

    // ---- Setting up a call ----

    private DownstreamCaller Caller(TimeSpan? retryDelay = null) =>
        new(
            Options.Create(new DownstreamSettings { RetryDelay = retryDelay ?? TimeSpan.Zero }),
            new LoggerFactory([_logs]).CreateLogger<DownstreamCaller>());

    private static readonly IReadOnlySet<string> KnownCodes = new HashSet<string> { "CardAlreadyLocked", "InvalidPan" };

    private static DownstreamCall Call(
        Script script,
        bool idempotent = true,
        TimeSpan? timeout = null,
        Func<HttpStatusCode, string?, ApiException?>? recognise = null,
        bool outcomeUnknown = false) =>
        new(
            Service: "test service",
            Operation: "test call",
            AttemptTimeout: timeout ?? Long,
            Idempotent: idempotent,
            Send: script.Send,
            RecognisedCodes: KnownCodes,
            Recognise: recognise ?? ((_, _) => null),
            OutcomeUnknownOnTimeout: outcomeUnknown);

    private static DownstreamBudget Budget(TimeSpan? duration = null, CancellationToken caller = default) =>
        new(caller, duration ?? Long);

    private Task<Thing> SendAsync(DownstreamCaller caller, DownstreamCall call, DownstreamBudget budget) =>
        caller.SendAsync<Thing>(call, budget, thing => !string.IsNullOrEmpty(thing.Name));

    private async Task<ApiException> FailureOfAsync(DownstreamCall call, DownstreamBudget? budget = null, DownstreamCaller? caller = null)
    {
        using var ownBudget = budget is null ? Budget() : null;
        return await Assert.ThrowsAsync<ApiException>(() => SendAsync(caller ?? Caller(), call, budget ?? ownBudget!).WaitAsync(Bound));
    }

    private static void AssertError(ApiException error, int status, string code)
    {
        Assert.Equal(status, error.StatusCode);
        Assert.Equal(code, error.Code);
        Assert.False(error.IsRejection); // the platform audits its own decisions; a failure isn't a security event (design §4.4)
        Assert.Null(error.InnerException);
    }

    private IEnumerable<LogEntry> CallerLog => _logs.Entries.Where(e => e.Category == typeof(DownstreamCaller).FullName);

    // ---- Success ----

    [Fact]
    public async Task SendAsync_SuccessfulAnswer_ReturnsTheBodyAfterOneAttempt()
    {
        var script = new Script(Ok("card"));
        using var budget = Budget();

        var thing = await SendAsync(Caller(), Call(script), budget);

        Assert.Equal("card", thing.Name);
        Assert.Equal(1, script.Attempts);
        Assert.Empty(CallerLog);
    }

    // ---- 503, timeouts and lost connections: retried once, if the call is safe to repeat (DS-02, DS-03, DS-04) ----

    [Fact]
    [Trait("AC", "DS-03")]
    public async Task SendAsync_ServiceUnavailableThenSuccess_RetriesOnceAndReturnsTheBody()
    {
        var script = new Script(Status(HttpStatusCode.ServiceUnavailable), Ok("card"));
        using var budget = Budget();

        var thing = await SendAsync(Caller(), Call(script), budget);

        Assert.Equal("card", thing.Name);
        Assert.Equal(2, script.Attempts);
    }

    [Fact]
    [Trait("AC", "DS-03")]
    public async Task SendAsync_ServiceUnavailableTwice_Throws503AfterTwoAttempts()
    {
        var script = new Script(Status(HttpStatusCode.ServiceUnavailable));

        var error = await FailureOfAsync(Call(script));

        AssertError(error, 503, ErrorCodes.DownstreamUnavailable);
        Assert.Equal(2, script.Attempts);
    }

    [Fact]
    [Trait("AC", "DS-02")]
    public async Task SendAsync_ServiceUnavailableForACallThatIsNotIdempotent_Throws503AfterOneAttempt()
    {
        var script = new Script(Status(HttpStatusCode.ServiceUnavailable), Ok());

        var error = await FailureOfAsync(Call(script, idempotent: false));

        AssertError(error, 503, ErrorCodes.DownstreamUnavailable);
        Assert.Equal(1, script.Attempts);
    }

    [Fact]
    [Trait("AC", "DS-03")]
    public async Task SendAsync_ConnectionFailureThenSuccess_RetriesOnce()
    {
        var script = new Script(Throws(new HttpRequestException("connection refused")), Ok("card"));
        using var budget = Budget();

        var thing = await SendAsync(Caller(), Call(script), budget);

        Assert.Equal("card", thing.Name);
        Assert.Equal(2, script.Attempts);
    }

    [Theory]
    [Trait("AC", "DS-03")]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    public async Task SendAsync_ConnectionFailureEveryTime_Throws503AfterAsManyAttemptsAsTheCallAllows(bool idempotent, int attempts)
    {
        var script = new Script(Throws(new HttpRequestException("connection refused")));

        var error = await FailureOfAsync(Call(script, idempotent));

        AssertError(error, 503, ErrorCodes.DownstreamUnavailable);
        Assert.Equal(attempts, script.Attempts);
    }

    [Fact]
    [Trait("AC", "DS-03")]
    public async Task SendAsync_AttemptTimesOutThenSuccess_RetriesOnceAndReturnsTheBody()
    {
        var script = new Script(Never, Ok("card"));
        using var budget = Budget();

        var thing = await SendAsync(Caller(), Call(script, timeout: TimeSpan.FromMilliseconds(50)), budget);

        Assert.Equal("card", thing.Name);
        Assert.Equal(2, script.Attempts);
    }

    [Fact]
    [Trait("AC", "DS-04")]
    public async Task SendAsync_AttemptTimesOutEveryTime_Throws504AfterTwoAttemptsWithNoDetail()
    {
        var script = new Script(Never);

        var error = await FailureOfAsync(Call(script, timeout: TimeSpan.FromMilliseconds(50)));

        AssertError(error, 504, ErrorCodes.DownstreamTimeout);
        Assert.Null(error.Detail);
        Assert.Equal(2, script.Attempts);
    }

    [Fact]
    [Trait("AC", "DS-04")]
    public async Task SendAsync_ChangingCallTimesOut_Throws504ThatSaysTheOutcomeIsUnknownAfterOneAttempt()
    {
        var script = new Script(Never);

        var error = await FailureOfAsync(Call(script, idempotent: false, timeout: TimeSpan.FromMilliseconds(50), outcomeUnknown: true));

        AssertError(error, 504, ErrorCodes.DownstreamTimeout);
        Assert.Contains("outcome is unknown", error.Detail);
        Assert.Contains("Repeating the request is safe", error.Detail);
        Assert.Equal(1, script.Attempts);
    }

    [Fact]
    [Trait("AC", "DS-04")]
    public async Task SendAsync_BodyThatNeverFinishes_TimesOutLikeAnyOtherAttempt()
    {
        // The headers arrive, the body doesn't: the timeout covers reading the body as well.
        Func<CancellationToken, Task<HttpResponseMessage>> stalledBody = _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new StallingStream()) { Headers = { ContentType = new("application/json") } },
        });
        var script = new Script(stalledBody);

        var error = await FailureOfAsync(Call(script, timeout: TimeSpan.FromMilliseconds(50)));

        AssertError(error, 504, ErrorCodes.DownstreamTimeout);
    }

    [Fact]
    [Trait("AC", "DS-03")]
    public async Task SendAsync_RetryDelay_IsWaitedBeforeTheRetry()
    {
        var script = new Script(Status(HttpStatusCode.ServiceUnavailable), Ok());
        using var budget = Budget();
        var clock = Stopwatch.StartNew();

        await SendAsync(Caller(retryDelay: TimeSpan.FromMilliseconds(250)), Call(script), budget);

        Assert.True(clock.Elapsed >= TimeSpan.FromMilliseconds(200), $"the retry came after only {clock.Elapsed}");
        Assert.Equal(2, script.Attempts);
    }

    // ---- Anything else: not retried (DS-03, DS-05) ----

    [Theory]
    [Trait("AC", "DS-05")]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Conflict)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task SendAsync_StatusTheCallDoesNotKnow_Throws502AndDoesNotRetry(HttpStatusCode status)
    {
        var script = new Script(Status(status), Ok());

        var error = await FailureOfAsync(Call(script));

        AssertError(error, 502, ErrorCodes.DownstreamError);
        Assert.Equal(1, script.Attempts);
    }

    public static TheoryData<string, string> UnreadableAnswers => new()
    {
        { "text/plain", "{\"name\":\"card\"}" },      // not JSON by its type
        { "application/json", "" },                   // empty
        { "application/json", "not json" },
        { "application/json", "[\"card\"]" },         // not an object
        { "application/json", "null" },
        { "application/json", "{\"name\":5}" },       // a field of the wrong type
        { "application/json", "{}" },                 // complete? no: the call needs a name
        { "application/json", "{\"name\":\"\"}" },
    };

    [Theory]
    [Trait("AC", "DS-05")]
    [MemberData(nameof(UnreadableAnswers))]
    public async Task SendAsync_SuccessWithABodyThatIsUnreadableOrIncomplete_Throws502AndDoesNotRetry(string contentType, string content)
    {
        var script = new Script(Body(HttpStatusCode.OK, content, contentType), Ok());

        var error = await FailureOfAsync(Call(script));

        AssertError(error, 502, ErrorCodes.DownstreamError);
        Assert.Equal(1, script.Attempts);
    }

    [Fact]
    [Trait("AC", "DS-05")]
    public async Task SendAsync_SuccessWithABodyLargerThanTheLimit_Throws502()
    {
        var huge = $$"""{"name":"{{new string('x', DownstreamFailures.MaxBodyBytes)}}"}""";
        var script = new Script(Body(HttpStatusCode.OK, huge));

        var error = await FailureOfAsync(Call(script));

        AssertError(error, 502, ErrorCodes.DownstreamError);
    }

    // ---- Answers the call knows ----

    [Fact]
    public async Task SendAsync_AnswerTheCallRecognises_ThrowsWhatTheCallSaysAndDoesNotRetry()
    {
        var script = new Script(Error(HttpStatusCode.Conflict, "CardAlreadyLocked"), Ok());
        var mapped = new ApiException(409, "CardAlreadyLocked", "The card is already locked");

        var error = await FailureOfAsync(Call(script, recognise: (status, code) =>
            status == HttpStatusCode.Conflict && code == "CardAlreadyLocked" ? mapped : null));

        Assert.Same(mapped, error);
        Assert.Equal(1, script.Attempts);
    }

    [Theory]
    [Trait("AC", "DS-09")]
    [InlineData("CardAlreadyLocked", "CardAlreadyLocked")]
    [InlineData("SomethingElse", null)]
    [InlineData("cardalreadylocked", null)] // codes are matched exactly
    [InlineData("", null)]
    public async Task SendAsync_ErrorCode_IsHandedToTheCallOnlyWhenItIsOneItKnows(string sent, string? handedOver)
    {
        var script = new Script(Error(HttpStatusCode.Conflict, sent));
        var seen = new List<string?>();

        await FailureOfAsync(Call(script, recognise: (_, code) =>
        {
            seen.Add(code);
            return null;
        }));

        Assert.Equal([handedOver], seen);
    }

    [Theory]
    [Trait("AC", "DS-09")]
    [InlineData("{\"code\":[\"InvalidPan\"]}")]
    [InlineData("{\"code\":5}")]
    [InlineData("{\"code\":null}")]
    [InlineData("[\"InvalidPan\"]")]
    [InlineData("not json")]
    [InlineData("")]
    public async Task SendAsync_ErrorBodyWithoutAUsableCode_IsHandedToTheCallWithNoCode(string content)
    {
        var script = new Script(Body(HttpStatusCode.BadRequest, content));
        var seen = new List<string?>();

        var error = await FailureOfAsync(Call(script, recognise: (_, code) =>
        {
            seen.Add(code);
            return null;
        }));

        Assert.Equal([(string?)null], seen);
        AssertError(error, 502, ErrorCodes.DownstreamError);
    }

    [Fact]
    [Trait("AC", "DS-09")]
    public async Task SendAsync_ErrorBodyLargerThanTheLimit_IsHandedToTheCallWithNoCode()
    {
        var huge = $$"""{"code":"InvalidPan","detail":"{{new string('x', DownstreamFailures.MaxBodyBytes)}}"}""";
        var script = new Script(Body(HttpStatusCode.BadRequest, huge));
        var seen = new List<string?>();

        await FailureOfAsync(Call(script, recognise: (_, code) =>
        {
            seen.Add(code);
            return null;
        }));

        Assert.Equal([(string?)null], seen);
    }

    // ---- The request budget (DS-08) ----

    [Fact]
    [Trait("AC", "DS-08")]
    public async Task SendAsync_BudgetRunsOutDuringAnAttempt_Throws504AtOnceWithoutARetry()
    {
        var script = new Script(Never);
        using var budget = Budget(TimeSpan.FromMilliseconds(100));

        var error = await FailureOfAsync(Call(script), budget);

        AssertError(error, 504, ErrorCodes.DownstreamTimeout);
        Assert.Equal(1, script.Attempts);
        Assert.True(budget.Expired);
        // One entry, and it says the budget ran out. It is not also an attempt timeout that was about to be retried.
        AssertLogged(Assert.Single(CallerLog), LogLevel.Warning, "test service test call", "BudgetExpired", "attempt 1 of 2");
    }

    [Fact]
    [Trait("AC", "DS-08")]
    public async Task SendAsync_BudgetRunsOutDuringTheRetryDelay_Throws504WithoutTheRetry()
    {
        var script = new Script(Status(HttpStatusCode.ServiceUnavailable), Ok());
        using var budget = Budget(TimeSpan.FromMilliseconds(100));

        var error = await FailureOfAsync(Call(script), budget, Caller(retryDelay: Long));

        AssertError(error, 504, ErrorCodes.DownstreamTimeout);
        Assert.Equal(1, script.Attempts);
    }

    [Fact]
    [Trait("AC", "DS-08")]
    public async Task SendAsync_BudgetShorterThanTheAttemptTimeout_EndsTheAttemptWhenTheBudgetDoes()
    {
        var script = new Script(Never);
        using var budget = Budget(TimeSpan.FromMilliseconds(100));
        var clock = Stopwatch.StartNew();

        await FailureOfAsync(Call(script, timeout: TimeSpan.FromSeconds(20)), budget);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"it waited {clock.Elapsed}");
    }

    [Fact]
    [Trait("AC", "DS-08")]
    public async Task SendAsync_ChangingCallRunsOutOfBudget_Throws504ThatSaysTheOutcomeIsUnknown()
    {
        var script = new Script(Never);
        using var budget = Budget(TimeSpan.FromMilliseconds(100));

        var error = await FailureOfAsync(Call(script, idempotent: false, outcomeUnknown: true), budget);

        Assert.Contains("outcome is unknown", error.Detail);
    }

    [Fact]
    [Trait("AC", "DS-08")]
    public async Task SendAsync_CallerLeavesDuringAnAttempt_ThrowsOperationCanceledAndIsNotATimeout()
    {
        var script = new Script(Never);
        using var caller = new CancellationTokenSource();
        using var budget = Budget(caller: caller.Token);

        var running = SendAsync(Caller(), Call(script), budget);
        await caller.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(Bound));
        Assert.Equal(1, script.Attempts);
        Assert.DoesNotContain(CallerLog, e => e.Message.Contains("TimedOut") || e.Message.Contains("BudgetExpired"));
    }

    [Fact]
    [Trait("AC", "DS-08")]
    public async Task SendAsync_CallerLeavesDuringTheRetryDelay_ThrowsOperationCanceled()
    {
        var script = new Script(Status(HttpStatusCode.ServiceUnavailable), Ok());
        using var caller = new CancellationTokenSource();
        using var budget = Budget(caller: caller.Token);

        var running = SendAsync(Caller(retryDelay: Long), Call(script), budget);
        await caller.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(Bound));
        Assert.Equal(1, script.Attempts);
    }

    // ---- What is logged, and what never is (DS-09, DS-07) ----

    [Fact]
    [Trait("AC", "DS-09")]
    public async Task SendAsync_ServiceUnavailable_LogsAWarningForEachAttemptWithTheStatus()
    {
        var script = new Script(Status(HttpStatusCode.ServiceUnavailable));

        await FailureOfAsync(Call(script));

        Assert.Collection(
            CallerLog,
            first => AssertLogged(first, LogLevel.Warning, "test service test call", "Unavailable", "attempt 1 of 2", "status 503"),
            second => AssertLogged(second, LogLevel.Warning, "test service test call", "Unavailable", "attempt 2 of 2", "status 503"));
    }

    [Fact]
    [Trait("AC", "DS-09")]
    public async Task SendAsync_TimeoutAndBudget_AreLoggedAsTheyAre()
    {
        await FailureOfAsync(Call(new Script(Never), timeout: TimeSpan.FromMilliseconds(40)));
        using var budget = Budget(TimeSpan.FromMilliseconds(60));
        await FailureOfAsync(Call(new Script(Never)), budget);

        Assert.Contains(CallerLog, e => e.Message.Contains("TimedOut on attempt 1 of 2"));
        Assert.Contains(CallerLog, e => e.Message.Contains("TimedOut on attempt 2 of 2"));
        Assert.Contains(CallerLog, e => e.Message.Contains("BudgetExpired on attempt 1 of 2"));
    }

    [Fact]
    [Trait("AC", "DS-09")]
    public async Task SendAsync_UnrecognisedCode_IsLoggedAsUnrecognisedAndNeverAsSent()
    {
        var script = new Script(Error(HttpStatusCode.InternalServerError, $"Echo{Pan}", detail: $"the number {Pan} is wrong"));

        var error = await FailureOfAsync(Call(script));

        var entry = Assert.Single(CallerLog);
        AssertLogged(entry, LogLevel.Warning, "UnexpectedAnswer", "status 500", "code Unrecognised");
        AssertNothingFromTheBody(entry, error);
    }

    [Fact]
    [Trait("AC", "DS-09")]
    public async Task SendAsync_RecognisedCode_IsLoggedWithTheCodeAndIsNotAWarning()
    {
        var script = new Script(Error(HttpStatusCode.Conflict, "CardAlreadyLocked", detail: Pan));

        var error = await FailureOfAsync(Call(script, recognise: (_, code) => new ApiException(409, code!, "The card is already locked")));

        var entry = Assert.Single(CallerLog);
        AssertLogged(entry, LogLevel.Information, "Refused", "status 409", "code CardAlreadyLocked");
        AssertNothingFromTheBody(entry, error);
    }

    [Fact]
    [Trait("AC", "DS-09")]
    public async Task SendAsync_RecognisedAnswerThatMeansTheApiIsAtFault_IsLoggedAsAnError()
    {
        var script = new Script(Error(HttpStatusCode.BadRequest, "InvalidPan", detail: Pan));

        await FailureOfAsync(Call(script, recognise: (_, _) =>
            new ApiException(500, ErrorCodes.InternalError, "Internal error")));

        var entry = Assert.Single(CallerLog);
        AssertLogged(entry, LogLevel.Error, "Refused", "status 400", "code InvalidPan");
    }

    [Fact]
    [Trait("AC", "DS-09")]
    public async Task SendAsync_ConnectionFailure_LogsTheExceptionTypeAndNotItsMessage()
    {
        var script = new Script(Throws(new HttpRequestException($"could not connect to the tokeniser with {Pan}")));

        var error = await FailureOfAsync(Call(script));

        Assert.All(CallerLog, entry =>
        {
            AssertLogged(entry, LogLevel.Warning, "ConnectionFailed", "exception type HttpRequestException");
            AssertNothingFromTheBody(entry, error);
            Assert.Null(entry.Exception);
        });
    }

    [Fact]
    [Trait("AC", "DS-07")]
    public async Task SendAsync_EveryKindOfFailure_GivesAnErrorWithFixedTextOnly()
    {
        var echoes = new[]
        {
            Body(HttpStatusCode.OK, $"{{\"name\":5,\"pan\":\"{Pan}\"}}"),
            Body(HttpStatusCode.InternalServerError, $"{{\"code\":\"{Pan}\",\"detail\":\"{Pan}\"}}"),
            Body(HttpStatusCode.ServiceUnavailable, $"{{\"detail\":\"{Pan}\"}}"),
            Body(HttpStatusCode.BadRequest, Pan, "text/plain"),
            Throws(new HttpRequestException(Pan)),
        };

        foreach (var echo in echoes)
        {
            var error = await FailureOfAsync(Call(new Script(echo)));

            Assert.DoesNotContain(Pan, error.Message);
            Assert.DoesNotContain(Pan, error.Detail ?? "");
            Assert.Null(error.InnerException);
        }

        Assert.NotEmpty(CallerLog);
        Assert.All(CallerLog, entry => Assert.DoesNotContain(Pan, entry.Message));
        Assert.All(CallerLog, entry => Assert.Null(entry.Exception));
    }

    private static void AssertLogged(LogEntry entry, LogLevel level, params string[] fragments)
    {
        Assert.Equal(level, entry.Level);
        foreach (var fragment in fragments)
            Assert.Contains(fragment, entry.Message);
    }

    private static void AssertNothingFromTheBody(LogEntry entry, ApiException error)
    {
        Assert.DoesNotContain(Pan, entry.Message);
        Assert.DoesNotContain("Echo", entry.Message);
        Assert.DoesNotContain("could not connect", entry.Message);
        Assert.DoesNotContain(Pan, error.Message);
        Assert.DoesNotContain(Pan, error.Detail ?? "");
        Assert.Null(entry.Exception);
    }

    /// <summary>A body that never gives up a byte, so that reading it can only end by being cancelled.</summary>
    private sealed class StallingStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
