using System.Diagnostics;
using System.Net;
using System.Text;
using CardControl.Api.Cards;
using CardControl.Api.Downstream;
using CardControl.Api.IntegrationTests.TestSupport;
using Microsoft.Extensions.Logging;

namespace CardControl.Api.IntegrationTests;

/// <summary>
/// What the API does when a downstream service is slow, down or says something unexpected (design §5, acceptance
/// criteria DS-02 to DS-09), against a fake that records every request. The rules themselves are checked at their
/// edges in the unit tests (<c>DownstreamCallerTests</c>); these check that the API applies them to its three calls:
/// tokenise, read the card, and lock or unlock. A retry doesn't wait here: the test host sets the delay to zero.
/// </summary>
public class DownstreamTests : IClassFixture<ApiFactory>
{
    private const string Pan = TestPans.CorporateOneActive;
    private static readonly string SecurityCategory = typeof(SecurityEvents).FullName!;
    private static readonly string CallerCategory = typeof(DownstreamCaller).FullName!;

    private readonly ApiFactory _factory;

    /// <summary>The shared host is for the tests that need nothing but the defaults. Each starts with nothing recorded or logged.</summary>
    public DownstreamTests(ApiFactory factory)
    {
        _factory = factory;
        _factory.Downstream.Reset();
        _factory.Logs.Clear();
    }

    // ---- Which call is which ----

    private static bool IsTokenise(HttpRequestMessage r) => r.Method == HttpMethod.Post && r.RequestUri!.AbsolutePath == "/tokens";

    private static bool IsRead(HttpRequestMessage r) => r.Method == HttpMethod.Get && r.RequestUri!.AbsolutePath.StartsWith("/cards/");

    private static bool IsChange(HttpRequestMessage r) =>
        r.Method == HttpMethod.Post && (r.RequestUri!.AbsolutePath.EndsWith("/lock") || r.RequestUri.AbsolutePath.EndsWith("/unlock"));

    private static bool IsTokenise(RecordedRequest r) => r.Method == HttpMethod.Post && r.Path == "/tokens";

    private static bool IsRead(RecordedRequest r) => r.Method == HttpMethod.Get && r.Path.StartsWith("/cards/");

    private static bool IsChange(RecordedRequest r) => r.Method == HttpMethod.Post && (r.Path.EndsWith("/lock") || r.Path.EndsWith("/unlock"));

    private static int Count(ApiFactory factory, Func<RecordedRequest, bool> which) => factory.Downstream.Requests.Count(which);

    // ---- What the fake says ----

    /// <summary>Answers requests for <paramref name="which"/> with <paramref name="answer"/>, which is given 1, 2, 3… for each such request, and <c>null</c> (healthy) to the others.</summary>
    private static Func<HttpRequestMessage, HttpResponseMessage?> For(
        Func<HttpRequestMessage, bool> which, Func<int, HttpResponseMessage?> answer)
    {
        var count = 0;
        return request => which(request) ? answer(Interlocked.Increment(ref count)) : null;
    }

    private static HttpResponseMessage Unavailable() =>
        FakeDownstream.Problem(HttpStatusCode.ServiceUnavailable, "ServiceUnavailable", "Injected fault.");

    private static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage?>> NeverFor(Func<HttpRequestMessage, bool> which) =>
        async (request, cancellationToken) =>
        {
            if (!which(request))
                return null;
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return null;
        };

    private static ApiFactory FactoryWith(params (string Setting, string Value)[] settings) =>
        new(settings.ToDictionary(s => s.Setting, s => (string?)s.Value));

    private static ApiFactory FastTimeouts() =>
        FactoryWith(("Tokenisation:Timeout", "00:00:00.100"), ("CardPlatform:Timeout", "00:00:00.100"));

    private static async Task<string> SendAsync(ApiFactory factory, HttpStatusCode status, string code, string route = CardRequest.LockRoute)
    {
        using var response = await factory.SendAsync(factory.RequestFor(Pan, route));
        return await response.IsProblemAsync(status, code);
    }

    // ---- DS-02: lock and unlock are never retried ----

    [Theory]
    [Trait("AC", "DS-02")]
    [InlineData(CardRequest.LockRoute)]
    [InlineData(CardRequest.UnlockRoute)]
    public async Task Lock_and_unlock_return_503_when_the_card_platform_is_unavailable_and_the_change_is_sent_once(string route)
    {
        var factory = _factory;
        factory.Downstream.Respond = For(IsChange, _ => Unavailable());

        var body = await SendAsync(factory, HttpStatusCode.ServiceUnavailable, "DownstreamUnavailable", route);

        Assert.DoesNotContain("Injected", body);
        Assert.DoesNotContain("ServiceUnavailable", body);
        Assert.Equal(1, Count(factory, IsChange));
        // 503 is a failure of the service and not a refusal by this API: no security event, only the downstream warning.
        var traceId = ProblemAssert.TraceIdOf(body);
        Assert.DoesNotContain(factory.Logs.Entries, e => e.Category == SecurityCategory && e.Message.Contains(traceId));
    }

    // ---- DS-03: the two calls that are safe to repeat get one retry ----

    [Fact]
    [Trait("AC", "DS-03")]
    public async Task Request_succeeds_after_one_retry_when_the_tokeniser_returns_503_once()
    {
        var factory = _factory;
        factory.Downstream.Respond = For(IsTokenise, n => n == 1 ? Unavailable() : null);

        using var response = await factory.SendAsync(factory.RequestFor(Pan));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, Count(factory, IsTokenise));
        Assert.Equal(1, Count(factory, IsChange));
    }

    [Fact]
    [Trait("AC", "DS-03")]
    public async Task Request_succeeds_after_one_retry_when_the_card_read_returns_503_once()
    {
        var factory = _factory;
        factory.Downstream.Respond = For(IsRead, n => n == 1 ? Unavailable() : null);

        using var response = await factory.SendAsync(factory.RequestFor(Pan));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, Count(factory, IsTokenise));
        Assert.Equal(2, Count(factory, IsRead));
        Assert.Equal(1, Count(factory, IsChange));
    }

    [Fact]
    [Trait("AC", "DS-03")]
    public async Task Each_idempotent_call_has_its_own_retry_in_the_same_request()
    {
        var factory = _factory;
        var tokenise = For(IsTokenise, n => n == 1 ? Unavailable() : null);
        var read = For(IsRead, n => n == 1 ? Unavailable() : null);
        factory.Downstream.Respond = request => tokenise(request) ?? read(request);

        using var response = await factory.SendAsync(factory.RequestFor(Pan));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, Count(factory, IsTokenise));
        Assert.Equal(2, Count(factory, IsRead));
        Assert.Equal(1, Count(factory, IsChange));
    }

    [Fact]
    [Trait("AC", "DS-03")]
    public async Task Returns_503_after_one_retry_when_the_tokeniser_keeps_returning_503()
    {
        var factory = _factory;
        factory.Downstream.Respond = For(IsTokenise, _ => Unavailable());

        await SendAsync(factory, HttpStatusCode.ServiceUnavailable, "DownstreamUnavailable");

        Assert.Equal(2, Count(factory, IsTokenise));
        Assert.Equal(0, Count(factory, IsRead));
    }

    [Fact]
    [Trait("AC", "DS-03")]
    public async Task Returns_503_after_one_retry_when_the_card_read_keeps_returning_503()
    {
        var factory = _factory;
        factory.Downstream.Respond = For(IsRead, _ => Unavailable());

        await SendAsync(factory, HttpStatusCode.ServiceUnavailable, "DownstreamUnavailable");

        Assert.Equal(2, Count(factory, IsRead));
        Assert.Equal(0, Count(factory, IsChange));
    }

    [Theory]
    [Trait("AC", "DS-03")]
    [InlineData("tokenise")]
    [InlineData("card read")]
    public async Task A_lost_connection_is_retried_once_and_then_503(string call)
    {
        var factory = _factory;
        Func<HttpRequestMessage, bool> which = call == "tokenise" ? IsTokenise : IsRead;
        factory.Downstream.Respond = For(which, _ => throw new HttpRequestException($"connection refused, sent {Pan}"));

        var body = await SendAsync(factory, HttpStatusCode.ServiceUnavailable, "DownstreamUnavailable");

        Assert.Equal(2, Count(factory, r => call == "tokenise" ? IsTokenise(r) : IsRead(r)));
        Assert.DoesNotContain(Pan, body);
        Assert.DoesNotContain(factory.Logs.Entries, e => e.Message.Contains("connection refused") || e.Exception is not null && e.Category == CallerCategory);
    }

    [Fact]
    [Trait("AC", "DS-09")]
    [Trait("AC", "PAN-01")]
    public async Task A_failed_call_is_logged_by_the_downstream_caller_alone_and_not_by_the_http_client_factory()
    {
        var factory = _factory;
        factory.Downstream.Respond = For(IsRead, _ => throw new HttpRequestException($"connection refused, sent {Pan}"));

        await SendAsync(factory, HttpStatusCode.ServiceUnavailable, "DownstreamUnavailable");

        // The factory's own logging would write the address and the whole exception, message and stack, at Information.
        Assert.DoesNotContain(factory.EveryLog.Entries, e => e.Category.StartsWith("System.Net.Http.HttpClient"));
        Assert.DoesNotContain(factory.EveryLog.Entries, e => e.Exception is not null);
        Assert.Contains(factory.Logs.Entries, e => e.Category == CallerCategory && e.Message.Contains("ConnectionFailed"));
    }

    [Theory]
    [Trait("AC", "DS-03")]
    [InlineData("tokenise", 500)]
    [InlineData("tokenise", 502)]
    [InlineData("card read", 500)]
    [InlineData("card read", 429)]
    public async Task An_answer_that_is_not_503_is_not_retried(string call, int status)
    {
        var factory = _factory;
        Func<HttpRequestMessage, bool> which = call == "tokenise" ? IsTokenise : IsRead;
        factory.Downstream.Respond = For(which, _ => new HttpResponseMessage((HttpStatusCode)status));

        await SendAsync(factory, HttpStatusCode.BadGateway, "DownstreamError");

        Assert.Equal(1, Count(factory, r => call == "tokenise" ? IsTokenise(r) : IsRead(r)));
    }

    // ---- DS-04: a call that doesn't answer in time ----

    [Fact]
    [Trait("AC", "DS-04")]
    public async Task Returns_504_when_the_tokeniser_does_not_answer_in_time_after_one_retry()
    {
        using var factory = FastTimeouts();
        factory.Downstream.RespondAsync = NeverFor(IsTokenise);

        var body = await SendAsync(factory, HttpStatusCode.GatewayTimeout, "DownstreamTimeout");

        Assert.DoesNotContain("outcome", body);
        Assert.Equal(2, Count(factory, IsTokenise));
        Assert.Equal(0, Count(factory, IsRead));
    }

    [Fact]
    [Trait("AC", "DS-04")]
    public async Task Returns_504_when_the_card_read_does_not_answer_in_time_after_one_retry()
    {
        using var factory = FastTimeouts();
        factory.Downstream.RespondAsync = NeverFor(IsRead);

        await SendAsync(factory, HttpStatusCode.GatewayTimeout, "DownstreamTimeout");

        Assert.Equal(2, Count(factory, IsRead));
        Assert.Equal(0, Count(factory, IsChange));
    }

    [Theory]
    [Trait("AC", "DS-04")]
    [InlineData(CardRequest.LockRoute)]
    [InlineData(CardRequest.UnlockRoute)]
    public async Task Returns_504_that_says_the_outcome_is_unknown_when_lock_or_unlock_does_not_answer_in_time(string route)
    {
        using var factory = FastTimeouts();
        factory.Downstream.RespondAsync = NeverFor(IsChange);

        var body = await SendAsync(factory, HttpStatusCode.GatewayTimeout, "DownstreamTimeout", route);

        Assert.Contains("outcome is unknown", body);
        Assert.Contains("Repeating the request is safe", body);
        Assert.Equal(1, Count(factory, IsChange));
    }

    // ---- DS-05: an answer that isn't one this API knows ----

    public static TheoryData<string, string> UnexpectedAnswers
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var call in new[] { "tokenise", "card read", "lock" })
                foreach (var answer in new[] { "status 500", "status 502", "status 429", "html", "empty body", "a JSON array", "not JSON" })
                    data.Add(call, answer);
            data.Add("tokenise", "an object without a token");
            data.Add("lock", "an object without a card");
            return data;
        }
    }

    private static HttpResponseMessage Answer(string answer) => answer switch
    {
        "status 500" => new HttpResponseMessage(HttpStatusCode.InternalServerError),
        "status 502" => new HttpResponseMessage(HttpStatusCode.BadGateway),
        "status 429" => new HttpResponseMessage(HttpStatusCode.TooManyRequests),
        "html" => Content(HttpStatusCode.OK, "<html>maintenance</html>", "text/html"),
        "empty body" => Content(HttpStatusCode.OK, "", "application/json"),
        "a JSON array" => Content(HttpStatusCode.OK, "[1,2,3]", "application/json"),
        "not JSON" => Content(HttpStatusCode.OK, "this is not json", "application/json"),
        "an object without a token" or "an object without a card" => Content(HttpStatusCode.OK, "{}", "application/json"),
        _ => throw new ArgumentOutOfRangeException(nameof(answer), answer, "Unknown test answer."),
    };

    private static HttpResponseMessage Content(HttpStatusCode status, string content, string contentType) =>
        new(status) { Content = new StringContent(content, Encoding.UTF8, contentType) };

    [Theory]
    [Trait("AC", "DS-05")]
    [MemberData(nameof(UnexpectedAnswers))]
    public async Task Returns_502_when_a_downstream_answer_is_unexpected_or_unreadable(string call, string answer)
    {
        var factory = _factory;
        Func<HttpRequestMessage, bool> which = call switch { "tokenise" => IsTokenise, "card read" => IsRead, _ => IsChange };
        factory.Downstream.Respond = For(which, _ => Answer(answer));

        var body = await SendAsync(factory, HttpStatusCode.BadGateway, "DownstreamError");

        Assert.DoesNotContain("maintenance", body);
        Assert.DoesNotContain("this is not json", body);
        // Nothing after the failed call was made, and the failed one was not sent again.
        var sent = factory.Downstream.Requests;
        Assert.Equal(call switch { "tokenise" => 1, "card read" => 2, _ => 3 }, sent.Count);
    }

    // ---- DS-10: a redirect is an answer, never followed ----

    public static TheoryData<string, int> Redirects
    {
        get
        {
            var data = new TheoryData<string, int>();
            foreach (var call in new[] { "tokenise", "card read", "lock" })
                foreach (var status in new[] { 307, 308 })
                    data.Add(call, status);
            return data;
        }
    }

    /// <remarks>
    /// The fake replaces the production handler, so this checks what the API does with the answer. That the production
    /// handler doesn't follow it is checked by <c>CardActionSetupTests</c> in the unit tests.
    /// </remarks>
    [Theory]
    [Trait("AC", "DS-10")]
    [MemberData(nameof(Redirects))]
    public async Task Returns_502_when_a_downstream_service_redirects_and_sends_nothing_elsewhere(string call, int status)
    {
        var factory = _factory;
        Func<HttpRequestMessage, bool> which = call switch { "tokenise" => IsTokenise, "card read" => IsRead, _ => IsChange };
        factory.Downstream.Respond = For(which, _ => new HttpResponseMessage((HttpStatusCode)status)
        {
            Headers = { Location = new Uri("/elsewhere", UriKind.Relative) },
        });

        await SendAsync(factory, HttpStatusCode.BadGateway, "DownstreamError");

        // Not retried, nothing after it was made, and nothing went to the address the answer named.
        var sent = factory.Downstream.Requests;
        Assert.Equal(call switch { "tokenise" => 1, "card read" => 2, _ => 3 }, sent.Count);
        Assert.DoesNotContain(sent, r => r.Path.StartsWith("/elsewhere"));
    }

    // ---- OPS-03 to OPS-05, DS-06: what the card platform says about a change ----

    public static TheoryData<string, int, string, string> RefusalsThePlatformMakes => new()
    {
        { CardRequest.LockRoute, 409, "CardAlreadyLocked", "The card is already locked" },
        { CardRequest.UnlockRoute, 409, "CardNotLocked", "The card isn't locked" },
        { CardRequest.LockRoute, 422, "CardCancelled", "The card is cancelled" },
        { CardRequest.UnlockRoute, 422, "CardCancelled", "The card is cancelled" },
        { CardRequest.LockRoute, 404, "CardNotFound", "Card not found" },
        { CardRequest.UnlockRoute, 404, "CardNotFound", "Card not found" },
    };

    [Theory]
    [Trait("AC", "OPS-03")]
    [Trait("AC", "OPS-04")]
    [Trait("AC", "OPS-05")]
    [Trait("AC", "AUD-02")]
    [Trait("AC", "AUD-03")]
    [MemberData(nameof(RefusalsThePlatformMakes))]
    public async Task A_refusal_of_the_change_is_passed_on_with_the_same_status_and_code_and_without_the_platforms_text(
        string route, int status, string code, string title)
    {
        var factory = _factory;
        factory.Downstream.Respond = For(IsChange, _ => FakeDownstream.Problem((HttpStatusCode)status, code, $"Their own text about {Pan}."));

        var body = await SendAsync(factory, (HttpStatusCode)status, code, route);

        Assert.Equal(title, System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("title").GetString());
        Assert.DoesNotContain("Their own text", body);
        Assert.DoesNotContain(Pan, body);
        Assert.Equal(1, Count(factory, IsChange));
        // The card platform records the attempt, so it is not one of the refusals this API logs as a security event.
        Assert.DoesNotContain(factory.Logs.Entries, e => e.Category == SecurityCategory);
        var entry = Assert.Single(factory.Logs.Entries, e => e.Category == CallerCategory);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Contains($"status {status}", entry.Message);
        Assert.Contains($"code {code}", entry.Message);
        Assert.DoesNotContain("Their own text", entry.Message);
        // The attempt and who made it are in the card platform's audit trail, so the user is in no log entry (D30).
        Assert.DoesNotContain(factory.Logs.Entries, e => e.Everything.Contains(CardRequest.DefaultUser));
    }

    [Theory]
    [Trait("AC", "DS-06")]
    [InlineData(CardRequest.LockRoute)]
    [InlineData(CardRequest.UnlockRoute)]
    public async Task Returns_500_and_logs_an_error_when_the_card_platform_says_the_change_was_a_bad_request(string route)
    {
        var factory = _factory;
        factory.Downstream.Respond = For(IsChange, _ =>
            FakeDownstream.Problem(HttpStatusCode.BadRequest, "InvalidRequest", $"'initiatingUser' is required, said about {Pan}."));

        var body = await SendAsync(factory, HttpStatusCode.InternalServerError, "InternalError", route);

        Assert.DoesNotContain("initiatingUser", body);
        Assert.DoesNotContain(Pan, body);
        Assert.Equal(1, Count(factory, IsChange));
        // It is this API's fault, so it is logged as an error with the status and code, and nothing else of the body.
        var entry = Assert.Single(factory.Logs.Entries, e => e.Category == CallerCategory);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Contains("status 400", entry.Message);
        Assert.Contains("code InvalidRequest", entry.Message);
        Assert.DoesNotContain("initiatingUser", entry.Message);
        Assert.DoesNotContain(Pan, entry.Message);
    }

    public static TheoryData<string, int, string?> RefusalsTheApiDoesNotKnow => new()
    {
        { CardRequest.LockRoute, 409, "CardCancelled" },
        { CardRequest.LockRoute, 409, "SomethingNew" },
        { CardRequest.LockRoute, 409, null },
        { CardRequest.UnlockRoute, 422, "CardNotLocked" },
        { CardRequest.LockRoute, 422, null },
        { CardRequest.LockRoute, 404, "SomethingNew" },
        { CardRequest.LockRoute, 404, null },
        { CardRequest.LockRoute, 400, "SomethingNew" },
        { CardRequest.LockRoute, 400, null },
        { CardRequest.LockRoute, 403, "CardCancelled" },
        { CardRequest.UnlockRoute, 429, null },
    };

    [Theory]
    [Trait("AC", "DS-05")]
    [Trait("AC", "DS-06")]
    [MemberData(nameof(RefusalsTheApiDoesNotKnow))]
    public async Task Returns_502_when_the_card_platform_refuses_the_change_with_a_status_and_code_that_dont_belong_together(
        string route, int status, string? code)
    {
        var factory = _factory;
        factory.Downstream.Respond = For(IsChange, _ => code is null
            ? new HttpResponseMessage((HttpStatusCode)status)
            : FakeDownstream.Problem((HttpStatusCode)status, code, "Their own text."));

        var body = await SendAsync(factory, HttpStatusCode.BadGateway, "DownstreamError", route);

        Assert.DoesNotContain("Their own text", body);
        Assert.Equal(1, Count(factory, IsChange));
        var entry = Assert.Single(factory.Logs.Entries, e => e.Category == CallerCategory);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains($"status {status}", entry.Message);
    }

    // ---- DS-07: what a downstream error says never reaches the partner or a log ----

    public static TheoryData<string, string, string, string> ErrorsThatEchoTheNumber => new()
    {
        { "tokenise", "500", "text/plain", Pan },
        { "tokenise", "400", "application/problem+json", $$"""{"code":"InvalidRequest","detail":"{{Pan}}"}""" },
        { "tokenise", "400", "application/problem+json", $$"""{"code":"{{Pan}}","detail":"{{Pan}}"}""" },
        { "tokenise", "503", "application/problem+json", $$"""{"code":"ServiceUnavailable","detail":"{{Pan}}"}""" },
        { "tokenise", "200", "application/json", $$"""{"cardToken":5,"pan":"{{Pan}}"}""" },
        { "card read", "500", "text/plain", Pan },
        { "card read", "409", "application/problem+json", $$"""{"code":"{{Pan}}","detail":"{{Pan}}"}""" },
        { "card read", "503", "application/problem+json", $$"""{"detail":"{{Pan}}"}""" },
        { "lock", "500", "application/problem+json", $$"""{"code":"{{Pan}}","detail":"{{Pan}}"}""" },
        { "lock", "503", "application/problem+json", $$"""{"detail":"{{Pan}}"}""" },
        { "lock", "200", "application/json", $$"""{"status":5,"pan":"{{Pan}}"}""" },
    };

    [Theory]
    [Trait("AC", "DS-07")]
    [MemberData(nameof(ErrorsThatEchoTheNumber))]
    public async Task A_downstream_error_that_contains_the_pan_reaches_neither_the_response_nor_the_log(
        string call, string status, string contentType, string content)
    {
        var factory = _factory;
        Func<HttpRequestMessage, bool> which = call switch { "tokenise" => IsTokenise, "card read" => IsRead, _ => IsChange };
        factory.Downstream.Respond = For(which, _ => Content((HttpStatusCode)int.Parse(status), content, contentType));

        using var response = await factory.SendAsync(factory.RequestFor(Pan));

        var body = await response.Content.ReadAsStringAsync();
        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(Pan, body);
        Assert.DoesNotContain(factory.Logs.Entries, e => e.Message.Contains(Pan) || e.Exception?.ToString().Contains(Pan) == true);
    }

    // ---- DS-08: one budget for all the calls of a request ----

    [Fact]
    [Trait("AC", "DS-08")]
    public async Task Returns_504_when_the_budget_runs_out_between_the_calls_and_never_sends_the_change()
    {
        using var factory = FactoryWith(("Downstream:RequestBudget", "00:00:00.400"));
        factory.Downstream.RespondAsync = async (request, cancellationToken) =>
        {
            // Each call alone is well inside the budget (and its own timeout). Together they are not.
            if (IsTokenise(request) || IsRead(request))
                await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
            return null;
        };
        var clock = Stopwatch.StartNew();

        await SendAsync(factory, HttpStatusCode.GatewayTimeout, "DownstreamTimeout");

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(3), $"it took {clock.Elapsed}, not about the 0.4 s budget");
        Assert.Equal(1, Count(factory, IsTokenise));
        Assert.Equal(1, Count(factory, IsRead)); // not retried: the budget was gone
        Assert.Equal(0, Count(factory, IsChange));
    }

    [Fact]
    [Trait("AC", "DS-08")]
    public async Task Returns_504_that_says_the_outcome_is_unknown_when_the_budget_runs_out_during_a_change()
    {
        using var factory = FactoryWith(("Downstream:RequestBudget", "00:00:00.300"));
        factory.Downstream.RespondAsync = NeverFor(IsChange);

        var body = await SendAsync(factory, HttpStatusCode.GatewayTimeout, "DownstreamTimeout");

        Assert.Contains("outcome is unknown", body);
        Assert.Equal(1, Count(factory, IsChange));
    }

    [Fact]
    [Trait("AC", "DS-08")]
    public async Task A_partner_who_goes_away_is_not_logged_as_a_timeout()
    {
        var factory = _factory;
        var stoppedWaiting = new TaskCompletionSource();
        factory.Downstream.RespondAsync = async (request, cancellationToken) =>
        {
            if (!IsRead(request))
                return null;
            cancellationToken.Register(() => stoppedWaiting.TrySetResult());
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return null;
        };
        using var client = factory.CreatePartnerClient();
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var request = factory.RequestFor(Pan);
        factory.WatchFor(request);
        using var message = request.ToMessage();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SendAsync(message, cancel.Token));

        // The API noticed that the request was aborted, and stopped waiting for the card platform.
        await stoppedWaiting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(200); // lets the API finish unwinding. A late "TimedOut" entry would show up here; the unit tests cover this exactly.
        Assert.DoesNotContain(factory.Logs.Entries, e => e.Category == CallerCategory);
        Assert.DoesNotContain(factory.Logs.Entries, e => e.Level >= LogLevel.Error);
        Assert.Equal(0, Count(factory, IsChange));
        Assert.Equal(1, Count(factory, IsRead));
        factory.AssertNothingLeaked(); // there is no response to read, but what was logged is still checked
    }

    // ---- DS-09: what is logged ----

    [Fact]
    [Trait("AC", "DS-09")]
    public async Task A_503_is_logged_for_each_attempt_with_the_service_the_call_and_the_status_and_nothing_from_its_body()
    {
        var factory = _factory;
        factory.Downstream.Respond = For(IsTokenise, _ => FakeDownstream.Problem(HttpStatusCode.ServiceUnavailable, "ServiceUnavailable", $"Injected fault for {Pan}."));

        await SendAsync(factory, HttpStatusCode.ServiceUnavailable, "DownstreamUnavailable");

        var entries = factory.Logs.Entries.Where(e => e.Category == CallerCategory).ToList();
        Assert.Equal(2, entries.Count);
        Assert.All(entries, e =>
        {
            Assert.Equal(LogLevel.Warning, e.Level);
            Assert.Contains("tokenisation tokenise", e.Message);
            Assert.Contains("status 503", e.Message);
            Assert.DoesNotContain("Injected", e.Message);
            Assert.DoesNotContain(Pan, e.Message);
        });
        Assert.Contains("attempt 1 of 2", entries[0].Message);
        Assert.Contains("attempt 2 of 2", entries[1].Message);
    }

    [Fact]
    [Trait("AC", "DS-09")]
    public async Task An_unrecognised_error_code_is_logged_as_unrecognised_and_not_as_sent()
    {
        var factory = _factory;
        factory.Downstream.Respond = For(IsRead, _ =>
            FakeDownstream.Problem(HttpStatusCode.InternalServerError, "SomethingNew", "internal detail"));

        await SendAsync(factory, HttpStatusCode.BadGateway, "DownstreamError");

        var entry = Assert.Single(factory.Logs.Entries, e => e.Category == CallerCategory);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("card platform get card", entry.Message);
        Assert.Contains("status 500", entry.Message);
        Assert.Contains("code Unrecognised", entry.Message);
        Assert.DoesNotContain("SomethingNew", entry.Message);
        Assert.DoesNotContain("internal detail", entry.Message);
    }

    [Fact]
    [Trait("AC", "DS-09")]
    public async Task A_recognised_error_code_is_logged_with_its_status()
    {
        var factory = _factory;
        factory.Downstream.Respond = For(IsRead, _ =>
            FakeDownstream.Problem(HttpStatusCode.InternalServerError, "ServiceUnavailable", "internal detail"));

        await SendAsync(factory, HttpStatusCode.BadGateway, "DownstreamError");

        var entry = Assert.Single(factory.Logs.Entries, e => e.Category == CallerCategory);
        Assert.Contains("status 500", entry.Message);
        Assert.Contains("code ServiceUnavailable", entry.Message);
    }
}
