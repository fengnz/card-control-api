using System.Text.Json;
using CardControl.Api.Errors;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CardControl.Api.UnitTests;

/// <summary>
/// How an exception becomes an answer (design §2, ERR-01): the status and code an <see cref="ApiException"/> asked
/// for, a fixed 500 for anything else, and no answer at all for a partner who has gone away.
/// </summary>
public sealed class ErrorHandlingTests : IDisposable
{
    private readonly ServiceProvider _services = new ServiceCollection().AddLogging().BuildServiceProvider();
    private readonly TestLogCapture _logs = new();

    public void Dispose() => _services.Dispose();

    private DefaultHttpContext Context(CancellationToken requestAborted = default)
    {
        var context = new DefaultHttpContext { RequestServices = _services, RequestAborted = requestAborted };
        context.Request.Method = "POST";
        context.Request.Path = "/v1/cards/lock";
        context.Response.Body = new MemoryStream();
        return context;
    }

    private UnexpectedExceptionHandler UnexpectedHandler() =>
        new(new LoggerFactory([_logs]).CreateLogger<UnexpectedExceptionHandler>());

    private static JsonElement BodyOf(HttpContext context)
    {
        context.Response.Body.Position = 0;
        return JsonDocument.Parse(context.Response.Body).RootElement.Clone();
    }

    // ---- ApiExceptionHandler ----

    [Fact]
    [Trait("AC", "ERR-01")]
    public async Task TryHandleAsync_ApiException_AnswersWithItsStatusCodeAndTitleAsProblemDetails()
    {
        var context = Context();
        var exception = new ApiException(StatusCodes.Status409Conflict, ErrorCodes.CardAlreadyLocked, "The card is already locked");

        var handled = await new ApiExceptionHandler().TryHandleAsync(context, exception, CancellationToken.None);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status409Conflict, context.Response.StatusCode);
        Assert.StartsWith("application/problem+json", context.Response.ContentType);
        var body = BodyOf(context);
        Assert.Equal(409, body.GetProperty("status").GetInt32());
        Assert.Equal(ErrorCodes.CardAlreadyLocked, body.GetProperty("code").GetString());
        Assert.Equal("The card is already locked", body.GetProperty("title").GetString());
        Assert.Equal(ProblemResults.TraceId(context), body.GetProperty("traceId").GetString());
        Assert.False(body.TryGetProperty("detail", out _));
    }

    [Fact]
    [Trait("AC", "ERR-01")]
    public async Task TryHandleAsync_ApiExceptionWithADetail_AnswersWithTheDetail()
    {
        var context = Context();
        var exception = new ApiException(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, "Invalid request", "'corporateId' is required.");

        await new ApiExceptionHandler().TryHandleAsync(context, exception, CancellationToken.None);

        Assert.Equal("'corporateId' is required.", BodyOf(context).GetProperty("detail").GetString());
    }

    [Fact]
    public async Task TryHandleAsync_ExceptionThatIsNotAnApiException_IsLeftToTheNextHandlerAndNothingIsWritten()
    {
        var context = Context();

        var handled = await new ApiExceptionHandler().TryHandleAsync(context, new InvalidOperationException("boom"), CancellationToken.None);

        Assert.False(handled);
        Assert.Equal(0, context.Response.Body.Length);
    }

    // ---- UnexpectedExceptionHandler ----

    [Fact]
    [Trait("AC", "ERR-01")]
    public async Task TryHandleAsync_AnyOtherException_Answers500WithFixedTextAndNothingOfTheCause()
    {
        var context = Context();

        var handled = await UnexpectedHandler().TryHandleAsync(context, new InvalidOperationException("something broke inside"), CancellationToken.None);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        var body = BodyOf(context);
        Assert.Equal(ErrorCodes.InternalError, body.GetProperty("code").GetString());
        Assert.Equal("Internal error", body.GetProperty("title").GetString());
        Assert.DoesNotContain("something broke inside", body.GetRawText());
        Assert.DoesNotContain("InvalidOperationException", body.GetRawText());
    }

    [Fact]
    [Trait("AC", "ERR-01")]
    public async Task TryHandleAsync_AnyOtherException_LogsItOnceAsAnErrorWithTheRequestLine()
    {
        var exception = new InvalidOperationException("something broke inside");

        await UnexpectedHandler().TryHandleAsync(Context(), exception, CancellationToken.None);

        var entry = Assert.Single(_logs.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Same(exception, entry.Exception);
        Assert.Contains("POST /v1/cards/lock", entry.Message);
    }

    [Fact]
    [Trait("AC", "DS-08")]
    public async Task TryHandleAsync_PartnerWentAway_IsHandledWithoutAnAnswerOrAnEntry()
    {
        using var aborted = new CancellationTokenSource();
        await aborted.CancelAsync();
        var context = Context(aborted.Token);

        var handled = await UnexpectedHandler().TryHandleAsync(context, new OperationCanceledException(aborted.Token), CancellationToken.None);

        // Nobody is listening, so nothing is written, and a partner leaving isn't an error of this API.
        Assert.True(handled);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal(0, context.Response.Body.Length);
        Assert.Empty(_logs.Entries);
    }

    [Fact]
    [Trait("AC", "DS-08")]
    public async Task TryHandleAsync_CancellationWhileThePartnerIsStillThere_IsAnUnexpectedErrorLikeAnyOther()
    {
        var context = Context(); // RequestAborted never fires

        await UnexpectedHandler().TryHandleAsync(context, new OperationCanceledException(), CancellationToken.None);

        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        Assert.Equal(LogLevel.Error, Assert.Single(_logs.Entries).Level);
    }

    [Fact]
    public async Task TryHandleAsync_PartnerWentAwayButTheExceptionIsAnotherKind_IsStillAnError()
    {
        using var aborted = new CancellationTokenSource();
        await aborted.CancelAsync();
        var context = Context(aborted.Token);

        await UnexpectedHandler().TryHandleAsync(context, new InvalidOperationException("a real bug"), CancellationToken.None);

        Assert.Equal(StatusCodes.Status500InternalServerError, context.Response.StatusCode);
        Assert.Single(_logs.Entries);
    }
}
