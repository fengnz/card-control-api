using System.Net;
using System.Text.Json;
using CardControl.Api.Errors;
using Microsoft.Extensions.Options;

namespace CardControl.Api.Downstream;

/// <summary>
/// Makes a downstream call under the rules of design §5: a timeout for each attempt, one budget for all the calls of
/// a partner request, one retry for a call that is safe to repeat, and every failure turned into an error with fixed
/// text and logged without the response body.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>2xx with a readable, complete body: the result.</item>
/// <item>503, an attempt that timed out, or no connection: retried once if the call is idempotent, after
/// <see cref="DownstreamSettings.RetryDelay"/>; then 503 <c>DownstreamUnavailable</c> or 504 <c>DownstreamTimeout</c>.</item>
/// <item>The budget runs out: 504 at once, no further attempt.</item>
/// <item>The partner goes away: the cancellation is rethrown, it is not a timeout.</item>
/// <item>Any other answer: the call's <see cref="DownstreamCall.Recognise"/> decides, and an answer it doesn't know
/// is a 502, not retried.</item>
/// </list>
/// What is logged is the service, the call, the attempt, the outcome, the status and a recognised code. Never a
/// body, and never an exception message: only its type.
/// </remarks>
public sealed class DownstreamCaller(IOptions<DownstreamSettings> settings, ILogger<DownstreamCaller> logger) : IDownstreamCaller
{
    private const int MaxAttempts = 2;
    private const string Unrecognised = "Unrecognised";

    /// <inheritdoc />
    public async Task<T> SendAsync<T>(DownstreamCall call, DownstreamBudget budget, Func<T, bool> isComplete)
        where T : class
    {
        var attempts = call.Idempotent ? MaxAttempts : 1;
        for (var attempt = 1; ; attempt++)
        {
            var (result, retryable) = await TryOnceAsync(call, budget, isComplete, attempt, attempts);
            if (result is not null)
                return result;
            if (attempt >= attempts)
                throw retryable!;

            await PauseAsync(call, budget, attempt, attempts);
        }
    }

    /// <summary>One attempt: the result, or the error to throw if there is no attempt left. Other failures are thrown.</summary>
    private async Task<(T? Result, ApiException? Retryable)> TryOnceAsync<T>(
        DownstreamCall call, DownstreamBudget budget, Func<T, bool> isComplete, int attempt, int attempts)
        where T : class
    {
        using var attemptTime = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
        attemptTime.CancelAfter(call.AttemptTimeout);
        try
        {
            using var response = await call.Send(attemptTime.Token);
            if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
            {
                Log(LogLevel.Warning, call, attempt, attempts, "Unavailable", (int)response.StatusCode, "-");
                return (null, DownstreamFailures.Unavailable());
            }

            var body = DownstreamFailures.IsJson(response.Content)
                ? await DownstreamFailures.ReadBodyAsync(response.Content, attemptTime.Token)
                : null;

            return response.IsSuccessStatusCode
                ? (Succeeded(call, response, body, isComplete, attempt, attempts), null)
                : throw Refused(call, response, body, attempt, attempts);
        }
        catch (OperationCanceledException) when (budget.CallerLeft)
        {
            throw;
        }
        catch (OperationCanceledException) when (budget.Expired)
        {
            Log(LogLevel.Warning, call, attempt, attempts, "BudgetExpired", null, "-");
            throw DownstreamFailures.Timeout(call.OutcomeUnknownOnTimeout);
        }
        catch (OperationCanceledException)
        {
            Log(LogLevel.Warning, call, attempt, attempts, "TimedOut", null, "-");
            return (null, DownstreamFailures.Timeout(call.OutcomeUnknownOnTimeout));
        }
        catch (HttpRequestException ex)
        {
            Log(LogLevel.Warning, call, attempt, attempts, "ConnectionFailed", null, "-", ex.GetType().Name);
            return (null, DownstreamFailures.Unavailable());
        }
    }

    private T Succeeded<T>(
        DownstreamCall call, HttpResponseMessage response, byte[]? body, Func<T, bool> isComplete, int attempt, int attempts)
        where T : class
    {
        T? value = null;
        if (body is not null)
        {
            try
            {
                value = JsonSerializer.Deserialize<T>(body, JsonSerializerOptions.Web);
            }
            catch (JsonException)
            {
                // Unreadable. Which part of the body is wrong isn't logged: it is the downstream's content.
            }
        }

        if (value is not null && isComplete(value))
            return value;

        Log(LogLevel.Warning, call, attempt, attempts, "UnreadableAnswer", (int)response.StatusCode, "-");
        throw DownstreamFailures.Unexpected();
    }

    private ApiException Refused(DownstreamCall call, HttpResponseMessage response, byte[]? body, int attempt, int attempts)
    {
        var code = body is null ? null : DownstreamFailures.ErrorCode(body);
        var recognised = code is not null && call.RecognisedCodes.Contains(code) ? code : null;
        var status = (int)response.StatusCode;

        if (call.Recognise(response.StatusCode, recognised) is { } error)
        {
            // An answer this API knows. Status 500 here means this API did something wrong (a card platform 400),
            // and not that the card platform did.
            var level = error.StatusCode >= 500 ? LogLevel.Error : LogLevel.Information;
            Log(level, call, attempt, attempts, "Refused", status, recognised ?? "-");
            return error;
        }

        Log(LogLevel.Warning, call, attempt, attempts, "UnexpectedAnswer", status, recognised ?? Unrecognised);
        return DownstreamFailures.Unexpected();
    }

    /// <summary>The pause before the retry. It ends early, with a 504, if the budget runs out in the meantime.</summary>
    private async Task PauseAsync(DownstreamCall call, DownstreamBudget budget, int attempt, int attempts)
    {
        try
        {
            await Task.Delay(settings.Value.RetryDelay, budget.Token);
        }
        catch (OperationCanceledException) when (!budget.CallerLeft)
        {
            Log(LogLevel.Warning, call, attempt, attempts, "BudgetExpired", null, "-");
            throw DownstreamFailures.Timeout(call.OutcomeUnknownOnTimeout);
        }
    }

    private void Log(
        LogLevel level, DownstreamCall call, int attempt, int attempts, string outcome, int? status, string code, string? exceptionType = null) =>
        logger.Log(
            level,
            "Downstream call {Service} {Operation}: {Outcome} on attempt {Attempt} of {Attempts}, status {Status}, code {Code}, exception type {ExceptionType}",
            call.Service,
            call.Operation,
            outcome,
            attempt,
            attempts,
            status?.ToString() ?? "-",
            code,
            exceptionType ?? "-");
}
