using System.Net;
using CardControl.Api.IntegrationTests.TestSupport;

namespace CardControl.Api.IntegrationTests;

/// <summary>
/// What the API accepts from the partner before it talks to anything else (design §2, acceptance criteria IN-01
/// to IN-05). Every rejection is a 400 <c>InvalidRequest</c>, nothing is sent downstream, and the error never
/// echoes the value that was rejected.
/// </summary>
public class InputValidationTests : IClassFixture<ApiFactory>
{
    private readonly ApiFactory _factory;

    public InputValidationTests(ApiFactory factory)
    {
        _factory = factory;
        _factory.Downstream.Reset();
    }

    // ---- IN-01: X-Initiating-User ----

    public static TheoryData<string, string[]> BadInitiatingUsers => new()
    {
        { "missing", [] },
        { "empty", [""] },
        { "blank", ["   "] },
        { "129 characters", [new string('a', 129)] },
        { "control character", ["jane\u0007smith"] },
        { "tab inside", ["jane\tsmith"] },
    };

    [Theory]
    [Trait("AC", "IN-01")]
    [MemberData(nameof(BadInitiatingUsers))]
    public async Task Bad_initiating_user_is_rejected(string scenario, string[] headerValues)
    {
        using var response = await _factory.SendAsync(_factory.RequestFor(TestPans.CorporateOneActive) with { InitiatingUser = headerValues });

        var body = await response.IsProblemAsync(HttpStatusCode.BadRequest, "InvalidRequest");
        Assert.Contains(CardRequest.InitiatingUserHeader, body);
        AssertNothingSentDownstream(scenario);
    }

    // ---- IN-02: header sent twice ----

    [Theory]
    [Trait("AC", "IN-02")]
    [InlineData("alice", "bob")]
    [InlineData("alice", "alice")]
    public async Task Initiating_user_sent_twice_is_rejected(string first, string second)
    {
        using var response = await _factory.SendAsync(_factory.RequestFor(TestPans.CorporateOneActive) with { InitiatingUser = [first, second] });

        var body = await response.IsProblemAsync(HttpStatusCode.BadRequest, "InvalidRequest");
        Assert.Contains("exactly once", body);
        AssertNothingSentDownstream($"{first} + {second}");
    }

    // ---- IN-03: corporateId ----

    public static TheoryData<string, string?> BadCorporateIds => new()
    {
        { "missing", null },
        { "empty", "" },
        { "blank", "   " },
        { "65 characters", new string('C', 65) },
        { "control character", "CORP-1001\u0007" },
        { "line break", "CORP-1001\r\nforged log line" },
    };

    [Theory]
    [Trait("AC", "IN-03")]
    [MemberData(nameof(BadCorporateIds))]
    public async Task Bad_corporate_id_is_rejected(string scenario, string? corporateId)
    {
        using var response = await _factory.SendAsync(_factory.RequestFor(TestPans.CorporateOneActive) with { CorporateId = corporateId });

        var body = await response.IsProblemAsync(HttpStatusCode.BadRequest, "InvalidRequest");
        Assert.Contains("corporateId", body);
        AssertNothingSentDownstream(scenario);
    }

    // ---- IN-04: encryptedPan ----

    public static TheoryData<string, string?> BadEncryptedPans => new()
    {
        { "missing", null },
        { "empty", "" },
        { "2049 characters", new string('x', 2049) },
    };

    [Theory]
    [Trait("AC", "IN-04")]
    [MemberData(nameof(BadEncryptedPans))]
    public async Task Bad_encrypted_pan_is_rejected(string scenario, string? encryptedPan)
    {
        using var response = await _factory.SendAsync(_factory.RequestFor(TestPans.CorporateOneActive) with { EncryptedPan = encryptedPan });

        var body = await response.IsProblemAsync(HttpStatusCode.BadRequest, "InvalidRequest");
        Assert.Contains("encryptedPan", body);
        AssertNothingSentDownstream(scenario);
    }

    [Fact]
    [Trait("AC", "IN-04")]
    public async Task Encrypted_pan_of_exactly_2048_characters_passes_validation_and_fails_to_decrypt()
    {
        using var response = await _factory.SendAsync(_factory.RequestFor(TestPans.CorporateOneActive) with { EncryptedPan = new string('x', 2048) });

        await response.IsProblemAsync(HttpStatusCode.BadRequest, "InvalidEncryptedPan");
        AssertNothingSentDownstream("2048 characters");
    }

    // ---- IN-05: the body ----

    public static TheoryData<string, string, string> BadBodies => new()
    {
        { "empty body", "application/json", "" },
        { "not JSON", "application/json", "this is not json" },
        { "truncated JSON", "application/json", "{\"corporateId\":\"CORP-1001\"," },
        { "JSON array", "application/json", "[]" },
        { "JSON null", "application/json", "null" },
        { "field of the wrong type", "application/json", "{\"corporateId\":5,\"encryptedPan\":\"x\"}" },
        { "plain text content type", "text/plain", "{\"corporateId\":\"CORP-1001\",\"encryptedPan\":\"x\"}" },
        { "form content type", "application/x-www-form-urlencoded", "corporateId=CORP-1001&encryptedPan=x" },
    };

    [Theory]
    [Trait("AC", "IN-05")]
    [MemberData(nameof(BadBodies))]
    public async Task Body_that_is_not_the_expected_JSON_is_rejected_in_the_error_shape(
        string scenario, string contentType, string rawBody)
    {
        using var response = await _factory.SendAsync(
            _factory.RequestFor(TestPans.CorporateOneActive) with { ContentType = contentType, RawBody = rawBody });

        await response.IsProblemAsync(HttpStatusCode.BadRequest, "InvalidRequest");
        AssertNothingSentDownstream(scenario);
    }

    // ---- The detail names the rule, never the value ----

    [Theory]
    [Trait("AC", "IN-01")]
    [Trait("AC", "IN-03")]
    [Trait("AC", "IN-04")]
    [Trait("AC", "IN-05")]
    [InlineData("initiating-user")]
    [InlineData("corporate-id")]
    [InlineData("encrypted-pan")]
    [InlineData("malformed-body")]
    public async Task Rejection_does_not_echo_the_rejected_value(string scenario)
    {
        const string marker = "marker-value-that-must-not-be-echoed";
        var request = _factory.RequestFor(TestPans.CorporateOneActive);
        request = scenario switch
        {
            "initiating-user" => request with { InitiatingUser = [marker + new string('u', 128)] },
            "corporate-id" => request with { CorporateId = marker + new string('C', 64) },
            "encrypted-pan" => request with { EncryptedPan = marker + new string('x', 2048) },
            "malformed-body" => request with { RawBody = "{\"encryptedPan\":\"" + marker },
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Unknown test scenario."),
        };

        using var response = await _factory.SendAsync(request);

        var body = await response.IsProblemAsync(HttpStatusCode.BadRequest, "InvalidRequest");
        Assert.DoesNotContain(marker, body);
    }

    // ---- Boundaries: the limits themselves are accepted ----

    [Fact]
    [Trait("AC", "IN-01")]
    public async Task Initiating_user_of_128_characters_after_trimming_is_accepted()
    {
        var request = _factory.RequestFor(TestPans.CorporateOneActive) with
        {
            InitiatingUser = ["  " + new string('u', 128) + "  "],
        };

        using var response = await _factory.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    [Trait("AC", "IN-03")]
    public async Task Corporate_id_of_64_characters_passes_validation()
    {
        // No partner has a 64-character corporate, so the request gets past validation and is then refused for
        // that reason: 403, not the 400 that a 65-character value gets.
        using var response = await _factory.SendAsync(_factory.RequestFor(TestPans.CorporateOneActive) with { CorporateId = new string('C', 64) });

        await response.IsProblemAsync(HttpStatusCode.Forbidden, "CorporateNotEnabled");
    }

    private void AssertNothingSentDownstream(string scenario) =>
        Assert.True(_factory.Downstream.Requests.Count == 0, $"'{scenario}' reached a downstream service.");
}
