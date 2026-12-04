using System.Net;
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
}
