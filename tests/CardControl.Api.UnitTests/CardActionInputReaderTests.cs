using System.Text;
using System.Text.Json;
using CardControl.Api.Cards;
using CardControl.Api.Errors;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace CardControl.Api.UnitTests;

/// <summary>
/// What the API accepts from the partner before it talks to anything else (design §2), checked on a bare
/// <see cref="HttpRequest"/> with no host. Each failure is a 400 <c>InvalidRequest</c> that names the rule and
/// never echoes the value that broke it.
/// </summary>
public class CardActionInputReaderTests
{
    private const string User = "jane.smith@acme.example";

    /// <summary>A request with a well-formed header and body, except for whatever the test passes in.</summary>
    private static HttpRequest Request(
        string[]? initiatingUser = null, string? corporateId = "CORP-1001", string? encryptedPan = "a.b.c.d.e",
        string? rawBody = null, string contentType = "application/json")
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.ContentType = contentType;

        var values = initiatingUser ?? [User];
        if (values.Length > 0)
            context.Request.Headers[CardActionInputReader.InitiatingUserHeader] = new StringValues(values);

        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(rawBody ?? BuildBody(corporateId, encryptedPan)));
        return context.Request;
    }

    private static string BuildBody(string? corporateId, string? encryptedPan)
    {
        var body = new Dictionary<string, string>();
        if (corporateId is not null)
            body["corporateId"] = corporateId;
        if (encryptedPan is not null)
            body["encryptedPan"] = encryptedPan;
        return JsonSerializer.Serialize(body);
    }

    private static Task<CardActionInput> ReadAsync(HttpRequest request) =>
        CardActionInputReader.ReadAsync(request, CancellationToken.None);

    private static async Task<ApiException> RejectedAsync(HttpRequest request)
    {
        var exception = await Assert.ThrowsAsync<ApiException>(() => ReadAsync(request));
        Assert.Equal(StatusCodes.Status400BadRequest, exception.StatusCode);
        Assert.Equal(ErrorCodes.InvalidRequest, exception.Code);
        Assert.True(exception.IsRejection, "a refused request must be logged as a security event");
        return exception;
    }

    // ---- A good request ----

    [Fact]
    [Trait("AC", "IN-01")]
    [Trait("AC", "IN-03")]
    [Trait("AC", "IN-04")]
    public async Task ReadAsync_WellFormedRequest_ReturnsTrimmedUserAndExactFields()
    {
        var input = await ReadAsync(Request(initiatingUser: ["  " + User + "  "]));

        Assert.Equal(User, input.InitiatingUser); // trimmed, because that is what the audit trail should hold
        Assert.Equal("CORP-1001", input.CorporateId);
        Assert.Equal("a.b.c.d.e", input.EncryptedPan);
    }

    [Fact]
    [Trait("AC", "IN-03")]
    public async Task ReadAsync_CorporateIdWithLeadingSpace_KeepsItUntrimmed()
    {
        // Not trimmed: it is compared exactly later on, so " CORP-1001" is then refused as a corporate that
        // isn't enabled, instead of silently becoming CORP-1001.
        var input = await ReadAsync(Request(corporateId: " CORP-1001"));

        Assert.Equal(" CORP-1001", input.CorporateId);
    }

    [Fact]
    [Trait("AC", "IN-05")]
    public async Task ReadAsync_UnknownField_IsIgnored()
    {
        var input = await ReadAsync(Request(rawBody: """{"corporateId":"CORP-1001","encryptedPan":"x","extra":{"a":1}}"""));

        Assert.Equal("CORP-1001", input.CorporateId);
    }

    // ---- IN-01: X-Initiating-User ----

    public static TheoryData<string, string[]> BadInitiatingUsers => new()
    {
        { "missing", [] },
        { "empty", [""] },
        { "blank", ["   "] },
        { "129 characters", [new string('a', 129)] },
        { "129 characters inside spaces", ["  " + new string('a', 129) + "  "] },
        { "control character", ["jane\u0007smith"] },
        { "delete character", ["jane\u007fsmith"] },
        { "tab inside", ["jane\tsmith"] },
        { "line break inside", ["jane\r\nforged log line"] },
    };

    [Theory]
    [Trait("AC", "IN-01")]
    [MemberData(nameof(BadInitiatingUsers))]
    public async Task ReadAsync_BadInitiatingUser_IsRejected(string scenario, string[] headerValues)
    {
        var exception = await RejectedAsync(Request(initiatingUser: headerValues));

        Assert.True(exception.Detail?.Contains(CardActionInputReader.InitiatingUserHeader), $"'{scenario}': the detail doesn't name the header");
    }

    [Theory]
    [Trait("AC", "IN-01")]
    [InlineData(1)]
    [InlineData(128)]
    public async Task ReadAsync_InitiatingUserWithinLimit_IsAccepted(int length)
    {
        var user = new string('u', length);

        var input = await ReadAsync(Request(initiatingUser: ["  " + user + "  "]));

        Assert.Equal(user, input.InitiatingUser);
    }

    // ---- IN-02: the header sent twice ----

    [Theory]
    [Trait("AC", "IN-02")]
    [InlineData("alice", "bob")]
    [InlineData("alice", "alice")]
    public async Task ReadAsync_InitiatingUserSentTwice_IsRejected(string first, string second)
    {
        var exception = await RejectedAsync(Request(initiatingUser: [first, second]));

        Assert.Contains("exactly once", exception.Detail);
    }

    // ---- IN-03: corporateId ----

    public static TheoryData<string, string?> BadCorporateIds => new()
    {
        { "missing", null },
        { "empty", "" },
        { "blank", "   " },
        { "65 characters", new string('C', 65) },
        { "control character", "CORP-1001\u0007" },
        { "delete character", "CORP-1001\u007f" },
        { "line break", "CORP-1001\r\nforged log line" },
    };

    [Theory]
    [Trait("AC", "IN-03")]
    [MemberData(nameof(BadCorporateIds))]
    public async Task ReadAsync_BadCorporateId_IsRejected(string scenario, string? corporateId)
    {
        var exception = await RejectedAsync(Request(corporateId: corporateId));

        Assert.True(exception.Detail?.Contains("corporateId"), $"'{scenario}': the detail doesn't name the field");
    }

    [Fact]
    [Trait("AC", "IN-03")]
    public async Task ReadAsync_CorporateIdOf64Characters_IsAccepted()
    {
        var input = await ReadAsync(Request(corporateId: new string('C', 64)));

        Assert.Equal(64, input.CorporateId.Length);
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
    public async Task ReadAsync_BadEncryptedPan_IsRejected(string scenario, string? encryptedPan)
    {
        var exception = await RejectedAsync(Request(encryptedPan: encryptedPan));

        Assert.True(exception.Detail?.Contains("encryptedPan"), $"'{scenario}': the detail doesn't name the field");
    }

    [Fact]
    [Trait("AC", "IN-04")]
    public async Task ReadAsync_EncryptedPanOf2048Characters_IsAccepted()
    {
        // Whether it decrypts is the decryptor's business, not the reader's.
        var input = await ReadAsync(Request(encryptedPan: new string('x', 2048)));

        Assert.Equal(2048, input.EncryptedPan.Length);
    }

    // ---- IN-05: the body ----

    public static TheoryData<string, string, string> BadBodies => new()
    {
        { "empty body", "application/json", "" },
        { "not JSON", "application/json", "this is not json" },
        { "truncated JSON", "application/json", "{\"corporateId\":\"CORP-1001\"," },
        { "JSON array", "application/json", "[]" },
        { "JSON null", "application/json", "null" },
        { "JSON string", "application/json", "\"CORP-1001\"" },
        { "field of the wrong type", "application/json", "{\"corporateId\":5,\"encryptedPan\":\"x\"}" },
        { "field that is an object", "application/json", "{\"corporateId\":\"CORP-1001\",\"encryptedPan\":{}}" },
        { "plain text content type", "text/plain", "{\"corporateId\":\"CORP-1001\",\"encryptedPan\":\"x\"}" },
        { "form content type", "application/x-www-form-urlencoded", "corporateId=CORP-1001&encryptedPan=x" },
    };

    [Theory]
    [Trait("AC", "IN-05")]
    [MemberData(nameof(BadBodies))]
    public async Task ReadAsync_BodyThatIsNotTheExpectedJson_IsRejected(string scenario, string contentType, string rawBody)
    {
        var exception = await RejectedAsync(Request(rawBody: rawBody, contentType: contentType));

        Assert.False(string.IsNullOrEmpty(exception.Detail), $"'{scenario}': the rejection says nothing about the rule");
    }

    [Fact]
    [Trait("AC", "IN-05")]
    public async Task ReadAsync_JsonContentTypeWithCharset_IsAccepted()
    {
        var input = await ReadAsync(Request(contentType: "application/json; charset=utf-8"));

        Assert.Equal("CORP-1001", input.CorporateId);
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
    public async Task ReadAsync_RejectedValue_IsNotEchoedInTheError(string scenario)
    {
        const string marker = "marker-value-that-must-not-be-echoed";
        var request = scenario switch
        {
            "initiating-user" => Request(initiatingUser: [marker + new string('u', 128)]),
            "corporate-id" => Request(corporateId: marker + new string('C', 64)),
            "encrypted-pan" => Request(encryptedPan: marker + new string('x', 2048)),
            "malformed-body" => Request(rawBody: "{\"encryptedPan\":\"" + marker),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Unknown test scenario."),
        };

        var exception = await RejectedAsync(request);

        Assert.DoesNotContain(marker, exception.Detail);
        Assert.DoesNotContain(marker, exception.Message);
    }

    // ---- What the input prints ----

    [Fact]
    [Trait("AC", "AUD-03")]
    public void ToString_CardActionInput_LeavesTheInitiatingUserOut()
    {
        var input = new CardActionInput(User, "CORP-1001", "a.b.c.d.e");

        var text = input.ToString();

        // Personal data, logged only by the security event of a refused request (design §4.5, D30).
        Assert.DoesNotContain(User, text);
        Assert.Contains("CORP-1001", text);
    }
}
