using System.Net;
using System.Text;
using CardControl.Api.Cards;
using CardControl.Api.IntegrationTests.TestSupport;

namespace CardControl.Api.IntegrationTests;

/// <summary>
/// What the API does with the encrypted PAN the partner sends (design §3 steps 4 and 5, §4.2). The unit tests check
/// each rule at its edges; these check that the API applies them: the answer, that nothing goes downstream, that the
/// refusal is logged, and that the response says nothing about why.
/// </summary>
public class EncryptedPanTests : IClassFixture<ApiFactory>
{
    private static readonly string SecurityCategory = typeof(SecurityEvents).FullName!;

    private readonly ApiFactory _factory;

    public EncryptedPanTests(ApiFactory factory)
    {
        _factory = factory;
        _factory.Downstream.Reset();
    }

    // ---- JWE-02: a JWE the API can't decrypt ----

    public static TheoryData<string> BadJweKinds => BadJwe.KindData();

    [Theory]
    [Trait("AC", "JWE-02")]
    [MemberData(nameof(BadJweKinds))]
    public async Task Lock_returns_400_InvalidEncryptedPan_for_a_JWE_that_is_wrong(string kind)
    {
        var jwe = BadJwe.Create(kind, _factory.JweKeys.PublicKey);

        using var response = await _factory.SendAsync(_factory.RequestFor(TestPans.CorporateOneActive) with { EncryptedPan = jwe });

        var body = await response.IsProblemAsync(HttpStatusCode.BadRequest, "InvalidEncryptedPan");
        Assert.Empty(_factory.Downstream.Requests);

        // One security event, found by the trace ID that is also in the response, and nothing from the JWE in the log.
        var traceId = ProblemAssert.TraceIdOf(body);
        var entry = Assert.Single(_factory.Logs.Entries, e => e.Category == SecurityCategory && e.Message.Contains(traceId));
        Assert.Contains("Request rejected: InvalidEncryptedPan", entry.Message);
        Assert.DoesNotContain(_factory.Logs.Entries, e => e.Message.Contains(jwe));
        Assert.DoesNotContain(jwe, body);
    }

    [Fact]
    [Trait("AC", "JWE-02")]
    public async Task Every_kind_of_bad_JWE_gets_the_same_response_apart_from_the_trace_id()
    {
        var bodies = new HashSet<string>();
        foreach (var kind in BadJwe.Kinds)
        {
            var jwe = BadJwe.Create(kind, _factory.JweKeys.PublicKey);
            using var response = await _factory.SendAsync(_factory.RequestFor(TestPans.CorporateOneActive) with { EncryptedPan = jwe });

            var body = await response.IsProblemAsync(HttpStatusCode.BadRequest, "InvalidEncryptedPan");
            bodies.Add(ProblemAssert.WithoutTraceId(body));
        }

        Assert.Single(bodies);
    }

    // ---- JWE-03: the JWE is fine, but what is in it is not a card number ----

    public static TheoryData<string> NotCardNumbers => new()
    {
        "empty",
        "11 digits",
        "20 digits",
        "spaces between the groups of digits",
        "dashes between the groups of digits",
        "a trailing line break",
        "a letter among the digits",
        "Arabic-Indic digits",
        "a UTF-16 number",
        "bytes that are not UTF-8",
    };

    private static byte[] PlaintextOf(string scenario) => scenario switch
    {
        "empty" => [],
        "11 digits" => Encoding.ASCII.GetBytes("41111111111"),
        "20 digits" => Encoding.ASCII.GetBytes("41111111111111111111"),
        "spaces between the groups of digits" => Encoding.ASCII.GetBytes("4111 1111 1111 1111"),
        "dashes between the groups of digits" => Encoding.ASCII.GetBytes("4111-1111-1111-1111"),
        "a trailing line break" => Encoding.ASCII.GetBytes("4111111111111111\n"),
        "a letter among the digits" => Encoding.ASCII.GetBytes("41111111111x1111"),
        "Arabic-Indic digits" => Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(char.ConvertFromUtf32(0x661), 16))),
        "a UTF-16 number" => [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("4111111111111111")],
        "bytes that are not UTF-8" => [.. Encoding.ASCII.GetBytes("411111111111111"), 0xE2, 0x82],
        _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Unknown test scenario."),
    };

    [Theory]
    [Trait("AC", "JWE-03")]
    [MemberData(nameof(NotCardNumbers))]
    public async Task Lock_returns_400_InvalidPan_when_the_JWE_holds_something_that_is_not_a_card_number(string scenario)
    {
        var plaintext = PlaintextOf(scenario);
        var jwe = TestJwe.EncryptWithHeader(TestJwe.GoodHeader(), plaintext, _factory.JweKeys.PublicKey);

        using var response = await _factory.SendAsync(_factory.RequestFor(TestPans.CorporateOneActive) with { EncryptedPan = jwe });

        var body = await response.IsProblemAsync(HttpStatusCode.BadRequest, "InvalidPan");

        // It is not sent to the tokeniser, or anywhere else.
        Assert.Empty(_factory.Downstream.Requests);

        var entry = Assert.Single(_factory.Logs.Entries, e => e.Category == SecurityCategory && e.Message.Contains(ProblemAssert.TraceIdOf(body)));
        Assert.Contains("Request rejected: InvalidPan", entry.Message);

        // What the partner put in the JWE is in neither the response nor the log.
        var value = Encoding.UTF8.GetString(plaintext);
        if (value.Length > 3)
        {
            Assert.DoesNotContain(value, body);
            Assert.DoesNotContain(_factory.Logs.Entries, e => e.Message.Contains(value));
        }
    }

    // ---- JWE-04: the tokenisation API refuses the number (its Luhn check) ----

    [Fact]
    [Trait("AC", "JWE-04")]
    public async Task Lock_returns_400_InvalidPan_when_the_tokeniser_refuses_the_number_and_does_not_repeat_what_it_said()
    {
        var number = TestPans.CorporateOneActive;
        // A tokeniser that puts the number it was sent into its error.
        _factory.Downstream.Respond = _ =>
            FakeDownstream.Problem(HttpStatusCode.BadRequest, "InvalidPan", $"'{number}' does not pass the Luhn check.");

        using var response = await _factory.SendAsync(_factory.RequestFor(number));

        var body = await response.IsProblemAsync(HttpStatusCode.BadRequest, "InvalidPan");
        Assert.DoesNotContain(number, body);
        Assert.DoesNotContain("Luhn", body);
        Assert.DoesNotContain(_factory.Logs.Entries, e => e.Message.Contains(number) || e.Exception?.ToString().Contains(number) == true);

        // Only the tokeniser was asked. The refusal is a security event, because it never reaches the card platform's audit trail.
        var request = Assert.Single(_factory.Downstream.Requests);
        Assert.Equal((HttpMethod.Post, "/tokens"), (request.Method, request.Path));
        Assert.Single(_factory.Logs.Entries, e => e.Category == SecurityCategory && e.Message.Contains(ProblemAssert.TraceIdOf(body)));
    }

    [Fact]
    [Trait("AC", "JWE-04")]
    public async Task The_tokenisers_refusal_and_the_format_check_give_the_same_response_apart_from_the_trace_id()
    {
        _factory.Downstream.Respond = _ => FakeDownstream.Problem(HttpStatusCode.BadRequest, "InvalidPan", "refused");
        using var refusedByTokeniser = await _factory.SendAsync(_factory.RequestFor(TestPans.CorporateOneActive));
        var tokeniserBody = await refusedByTokeniser.IsProblemAsync(HttpStatusCode.BadRequest, "InvalidPan");

        using var refusedByFormat = await _factory.SendAsync(_factory.RequestFor("41111111111"));
        var formatBody = await refusedByFormat.IsProblemAsync(HttpStatusCode.BadRequest, "InvalidPan");

        Assert.Equal(ProblemAssert.WithoutTraceId(formatBody), ProblemAssert.WithoutTraceId(tokeniserBody));
    }

    [Theory]
    [Trait("AC", "JWE-04")]
    [InlineData(400, "application/problem+json", """{"code":"InvalidRequest","detail":"4111111111111111"}""")]
    [InlineData(400, "application/json", """{"detail":"an error with no code, for 4111111111111111"}""")]
    [InlineData(400, "application/json", """{"code":["InvalidPan"],"detail":"4111111111111111"}""")]
    [InlineData(400, "application/json", """{"code":"invalidpan","detail":"4111111111111111"}""")]
    [InlineData(400, "application/json", """["InvalidPan"]""")]
    [InlineData(400, "text/plain", "InvalidPan: 4111111111111111")]
    [InlineData(400, "application/json", "")]
    [InlineData(422, "application/problem+json", """{"code":"InvalidPan","detail":"4111111111111111"}""")]
    public async Task Lock_returns_502_when_a_tokeniser_error_is_anything_but_a_400_InvalidPan(int status, string contentType, string content)
    {
        _factory.Downstream.Respond = _ => new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent(content, Encoding.UTF8, contentType),
        };

        using var response = await _factory.SendAsync(_factory.RequestFor(TestPans.CorporateOneActive));

        var body = await response.IsProblemAsync(HttpStatusCode.BadGateway, "DownstreamError");
        Assert.DoesNotContain(TestPans.CorporateOneActive, body);
        Assert.DoesNotContain(_factory.Logs.Entries, e => e.Message.Contains(TestPans.CorporateOneActive));
    }
}
