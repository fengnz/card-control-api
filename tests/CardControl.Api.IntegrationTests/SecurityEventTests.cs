using System.Net;
using System.Text.Json;
using CardControl.Api.Cards;
using CardControl.Api.IntegrationTests.TestSupport;
using Microsoft.Extensions.Logging;

namespace CardControl.Api.IntegrationTests;

/// <summary>
/// A request this API refuses itself never reaches the card platform, and so never reaches its audit trail. It is
/// logged as a security event instead, with the partner, the reason and the trace ID (design §4.4, AUD-02).
/// </summary>
public class SecurityEventTests : IClassFixture<ApiFactory>
{
    private static readonly string SecurityCategory = typeof(SecurityEvents).FullName!;

    private readonly ApiFactory _factory;

    public SecurityEventTests(ApiFactory factory)
    {
        _factory = factory;
        _factory.Downstream.Reset();
    }

    [Theory]
    [Trait("AC", "AUD-02")]
    [InlineData("missing-initiating-user")]
    [InlineData("bad-corporate-id")]
    [InlineData("undecryptable-pan")]
    [InlineData("not-a-card-number")]
    [InlineData("number-the-tokeniser-refuses")]
    [InlineData("corporate-not-enabled")]
    [InlineData("unknown-partner")]
    [InlineData("card-of-another-corporate")]
    [InlineData("card-unknown-to-the-platform")]
    public async Task Rejected_request_is_logged_with_the_partner_the_reason_and_the_trace_id(string scenario)
    {
        var request = _factory.RequestFor(TestPans.CorporateOneActive);
        TokenSpec? token = null;
        HttpStatusCode status;
        string code, partner = "partner-app";
        string? corporate = null, user = null; // null: not validated, so not logged

        switch (scenario)
        {
            case "missing-initiating-user":
                request = request with { InitiatingUser = [] };
                (status, code) = (HttpStatusCode.BadRequest, "InvalidRequest");
                break;
            case "bad-corporate-id":
                request = request with { CorporateId = "CORP-1001\r\nforged log line" };
                (status, code) = (HttpStatusCode.BadRequest, "InvalidRequest");
                break;
            case "undecryptable-pan":
                request = request with { EncryptedPan = "garbage-that-is-not-a-jwe" };
                (status, code, corporate, user) = (HttpStatusCode.BadRequest, "InvalidEncryptedPan", "CORP-1001", "jane.smith@acme.example");
                break;
            case "not-a-card-number":
                request = request with { EncryptedPan = _factory.EncryptPan("4111-1111-1111-1111") };
                (status, code, corporate, user) = (HttpStatusCode.BadRequest, "InvalidPan", "CORP-1001", "jane.smith@acme.example");
                break;
            case "number-the-tokeniser-refuses":
                _factory.Downstream.Respond = _ => FakeDownstream.Problem(HttpStatusCode.BadRequest, "InvalidPan", "refused");
                (status, code, corporate, user) = (HttpStatusCode.BadRequest, "InvalidPan", "CORP-1001", "jane.smith@acme.example");
                break;
            case "corporate-not-enabled":
                request = request with { CorporateId = "CORP-3003" };
                (status, code, corporate, user) = (HttpStatusCode.Forbidden, "CorporateNotEnabled", "CORP-3003", "jane.smith@acme.example");
                break;
            case "unknown-partner":
                token = new TokenSpec { AuthorizedParty = "unknown-partner" };
                (status, code, partner, corporate, user) = (HttpStatusCode.Forbidden, "CorporateNotEnabled", "unknown-partner", "CORP-1001", "jane.smith@acme.example");
                break;
            case "card-of-another-corporate":
                _factory.Downstream.CardCorporateId = "CORP-2002";
                (status, code, corporate, user) = (HttpStatusCode.NotFound, "CardNotFound", "CORP-1001", "jane.smith@acme.example");
                break;
            case "card-unknown-to-the-platform":
                _factory.Downstream.Respond = r => r.Method == HttpMethod.Get
                    ? new HttpResponseMessage(HttpStatusCode.NotFound)
                    : FakeDownstream.TokenResponse();
                (status, code, corporate, user) = (HttpStatusCode.NotFound, "CardNotFound", "CORP-1001", "jane.smith@acme.example");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Unknown test scenario.");
        }

        using var response = await _factory.SendAsync(request, token);

        var traceId = TraceIdOf(await response.IsProblemAsync(status, code));

        // Nothing was changed: no lock or unlock was sent.
        Assert.DoesNotContain(_factory.Downstream.Requests, r => r.Path.EndsWith("/lock") || r.Path.EndsWith("/unlock"));

        // One security event for this request, found by the trace ID that is also in the response.
        var entry = Assert.Single(SecurityEventsFor(traceId));
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Equal(SecurityEvents.RequestRejected.Id, entry.EventId.Id);
        Assert.Contains($"Request rejected: {code}", entry.Message);
        Assert.Contains($"for partner {partner},", entry.Message);
        Assert.Contains($"corporate {corporate ?? "-"},", entry.Message);
        Assert.Contains($"initiating user {user ?? "-"},", entry.Message);
        Assert.DoesNotContain('\n', entry.Message); // a caller can't start a line of its own

        // Nothing the API logs contains the PAN, the JWE the partner sent, or the value that failed validation.
        Assert.DoesNotContain(_factory.Logs.Entries, e => e.Message.Contains(TestPans.CorporateOneActive));
        Assert.DoesNotContain(_factory.Logs.Entries, e => request.EncryptedPan is { Length: > 10 } jwe && e.Message.Contains(jwe));
        Assert.DoesNotContain(_factory.Logs.Entries, e => e.Message.Contains("forged log line"));
    }

    [Fact]
    [Trait("AC", "AUD-02")]
    public async Task Successful_request_is_not_a_security_event()
    {
        const string user = "audit-success@acme.example";

        using var response = await _factory.SendAsync(
            _factory.RequestFor(TestPans.CorporateOneActive) with { InitiatingUser = [user] });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(_factory.Logs.Entries, e => e.Category == SecurityCategory && e.Message.Contains(user));
    }

    [Fact]
    [Trait("AC", "AUD-02")]
    public async Task Downstream_failure_is_not_a_security_event()
    {
        _factory.Downstream.Respond = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);

        using var response = await _factory.SendAsync(_factory.RequestFor(TestPans.CorporateOneActive));

        var traceId = TraceIdOf(await response.IsProblemAsync(HttpStatusCode.BadGateway, "DownstreamError"));
        Assert.Empty(SecurityEventsFor(traceId));
    }

    private static string TraceIdOf(string problemBody)
    {
        using var document = JsonDocument.Parse(problemBody);
        return document.RootElement.GetProperty("traceId").GetString()!;
    }

    private List<LogEntry> SecurityEventsFor(string traceId) =>
        _factory.Logs.Entries.Where(e => e.Category == SecurityCategory && e.Message.Contains(traceId)).ToList();
}
