using System.Diagnostics;
using CardControl.Api.Cards;
using CardControl.Api.Errors;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace CardControl.Api.UnitTests;

/// <summary>
/// A request the API refuses itself is logged as one Warning (design §4.4). These check the entry's level, event
/// ID and wording; the integration tests check that every kind of refusal produces one.
/// </summary>
public class SecurityEventsTests
{
    private readonly TestLogCapture _logs = new();
    private readonly SecurityEvents _events;

    public SecurityEventsTests()
    {
        var factory = LoggerFactory.Create(builder => builder.AddProvider(_logs).SetMinimumLevel(LogLevel.Trace));
        _events = new SecurityEvents(factory.CreateLogger<SecurityEvents>());
    }

    private static HttpContext Context() => new DefaultHttpContext { TraceIdentifier = "trace-from-the-request" };

    private static ApiException Refusal(string code, string? detail = null) =>
        new(StatusCodes.Status400BadRequest, code, "title", detail, isRejection: true);

    private LogEntry Single() => Assert.Single(_logs.Entries);

    [Fact]
    [Trait("AC", "AUD-02")]
    public void Rejected_Refusal_LogsOneWarningWithEventId1001()
    {
        _events.Rejected(Context(), "partner-app", Refusal(ErrorCodes.CorporateNotEnabled), new CardActionInput("jane", "CORP-3003", "jwe"));

        var entry = Single();
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Equal(1001, entry.EventId.Id);
        Assert.Equal(nameof(SecurityEvents.RequestRejected), entry.EventId.Name);
        Assert.Equal(typeof(SecurityEvents).FullName, entry.Category);
        Assert.Null(entry.Exception);
    }

    [Fact]
    [Trait("AC", "AUD-02")]
    public void Rejected_ValidatedInput_LogsPartnerReasonCorporateUserAndTraceId()
    {
        _events.Rejected(Context(), "partner-app", Refusal(ErrorCodes.CorporateNotEnabled), new CardActionInput("jane", "CORP-3003", "jwe"));

        Assert.Equal(
            "Request rejected: CorporateNotEnabled for partner partner-app, corporate CORP-3003, initiating user jane, trace ID trace-from-the-request",
            Single().Message);
    }

    [Fact]
    [Trait("AC", "AUD-02")]
    public void Rejected_ValidationFailure_LogsRuleAndDashesForCorporateAndUser()
    {
        // Validation failed, so nothing the caller sent can be trusted in a log line: both show as "-".
        var reason = Refusal(ErrorCodes.InvalidRequest, "'corporateId' is required, at most 64 characters, with no control characters.");

        _events.Rejected(Context(), "partner-app", reason, input: null);

        Assert.Equal(
            "Request rejected: InvalidRequest ('corporateId' is required, at most 64 characters, with no control characters.) "
            + "for partner partner-app, corporate -, initiating user -, trace ID trace-from-the-request",
            Single().Message);
    }

    [Fact]
    [Trait("AC", "AUD-02")]
    public void Rejected_WithActivity_LogsTheActivityIdAsTraceId()
    {
        using var activity = new Activity("a-request").Start();

        _events.Rejected(Context(), "partner-app", Refusal(ErrorCodes.InvalidRequest), input: null);

        var message = Single().Message;
        Assert.Contains($"trace ID {activity.Id}", message);
        Assert.Equal(activity.Id, ProblemResults.TraceId(Context()));
        Assert.DoesNotContain("trace-from-the-request", message);
    }

    [Fact]
    [Trait("AC", "AUD-02")]
    public void TraceId_NoActivity_ReturnsTheRequestIdentifier()
    {
        Assert.Null(Activity.Current);

        Assert.Equal("trace-from-the-request", ProblemResults.TraceId(Context()));
    }

    [Fact]
    [Trait("AC", "AUD-02")]
    public void Rejected_InputWithEncryptedPan_NeverLogsIt()
    {
        const string jwe = "eyJhbGciOiJSU0EtT0FFUC0yNTYifQ.secret.parts.of.a.jwe";

        _events.Rejected(Context(), "partner-app", Refusal(ErrorCodes.InvalidEncryptedPan), new CardActionInput("jane", "CORP-1001", jwe));

        var entry = Single();
        LeakScan.AssertNone([entry], [Secret.Jwe(jwe)]);
        Assert.DoesNotContain("secret", entry.Everything);
    }
}
