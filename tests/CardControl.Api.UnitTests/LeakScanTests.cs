using Microsoft.Extensions.Logging;
using Xunit.Sdk;

namespace CardControl.Api.UnitTests;

/// <summary>
/// The scan behind PAN-01 has to find a leak wherever a log entry can hold one, or "no leak found" means nothing. These
/// tests plant a number in each place and check that it is reported there, and that ordinary text isn't.
/// </summary>
public class LeakScanTests
{
    private const string Number = "4111111111111111";
    private const string Jwe = "eyJhbGciOiJSU0EtT0FFUC0yNTYifQ.ZW5jcnlwdGVka2V5.aXY.Y2lwaGVydGV4dA.dGFn";

    private static readonly Secret[] TheNumber = [Secret.Pan(Number)];

    private static LogEntry Entry(
        string message, Exception? exception = null, string[]? state = null, LogLevel level = LogLevel.Information) =>
        new("Some.Category", level, new EventId(7), message, exception, state);

    private static IReadOnlyList<string> Find(LogEntry entry, params Secret[] secrets) => LeakScan.Find([entry], secrets);

    // ---- Every place a log entry holds text ----

    [Fact]
    [Trait("AC", "PAN-01")]
    public void Find_NumberInTheMessage_ReportsTheMessage()
    {
        var found = Assert.Single(Find(Entry($"Card {Number} was locked"), TheNumber));

        Assert.Contains("message", found);
        Assert.Contains("a card number", found);
    }

    [Fact]
    [Trait("AC", "PAN-01")]
    public void Find_NumberOnlyInAStructuredValue_ReportsTheValueAndNotTheMessage()
    {
        // The template has no place for it, so the message is clean and the value is still in what a log sink receives.
        var found = Assert.Single(Find(Entry("Card was locked", state: ["Card=ctok_1", $"Pan={Number}"]), TheNumber));

        Assert.Contains("structured value", found);
    }

    [Fact]
    [Trait("AC", "PAN-01")]
    public void Find_NumberInTheExceptionMessage_ReportsTheException()
    {
        var found = Assert.Single(Find(Entry("Failed", new InvalidOperationException($"bad value {Number}")), TheNumber));

        Assert.Contains("exception", found);
    }

    [Fact]
    [Trait("AC", "PAN-01")]
    public void Find_NumberInAnInnerException_ReportsTheException()
    {
        var exception = new InvalidOperationException("outer", new FormatException($"The input string '{Number}' was not in a correct format"));

        var found = Assert.Single(Find(Entry("Failed", exception), TheNumber));

        Assert.Contains("exception", found);
    }

    [Fact]
    [Trait("AC", "PAN-01")]
    public void Find_NumberInATraceEntry_ReportsItWhateverTheLevel()
    {
        Assert.Single(Find(Entry($"detail {Number}", level: LogLevel.Trace), TheNumber));
    }

    [Fact]
    [Trait("AC", "PAN-01")]
    public void Find_NumberInAResponseBodyOrHeader_ReportsWhichOne()
    {
        var found = LeakScan.Find(
            [],
            TheNumber,
            ("response body", $"{{\"detail\":\"{Number}\"}}"),
            ("response header Location", $"/cards/{Number}"),
            ("response header Date", "Fri, 04 Dec 2026 01:02:03 GMT"));

        Assert.Equal(2, found.Count);
        Assert.Contains("response body", found[0]);
        Assert.Contains("response header Location", found[1]);
    }

    [Fact]
    [Trait("AC", "PAN-01")]
    public void Find_EntryThatHoldsTheNumberInSeveralPlaces_ReportsEachPlace()
    {
        var found = Find(Entry($"a {Number}", new Exception(Number), [$"x={Number}"]), TheNumber);

        Assert.Equal(3, found.Count(f => f.Contains("a card number")));
    }

    // ---- The JWE, and numbers that nobody registered ----

    [Fact]
    [Trait("AC", "PAN-01")]
    public void Find_RegisteredJwe_IsReportedAsAnEncryptedPan()
    {
        var found = Assert.Single(Find(Entry($"input {Jwe}"), Secret.Jwe(Jwe)), f => f.Contains("an encrypted PAN"));

        Assert.DoesNotContain(Jwe, found);
    }

    [Fact]
    [Trait("AC", "PAN-01")]
    public void Find_JweNobodyRegistered_IsFoundByItsShape()
    {
        var found = Assert.Single(Find(Entry($"input {Jwe}")));

        Assert.Contains("JWE", found);
    }

    [Theory]
    [Trait("AC", "PAN-01")]
    [InlineData("failed for 5500005555555559")]
    [InlineData("failed for 5500005555555559.")]
    [InlineData("failed for \"5500005555555559\"")]
    [InlineData("{\"pan\":5500005555555559}")]
    [InlineData("pan=123456789012")]
    [InlineData("pan=1234567890123456789")]
    public void Find_NumberNobodyRegistered_IsFoundByItsShape(string message)
    {
        var found = Assert.Single(Find(Entry(message)));

        Assert.Contains("12 to 19 digit number", found);
    }

    // ---- Text that is not a leak ----

    [Theory]
    [Trait("AC", "PAN-01")]
    [InlineData("************1111")]                                  // what a Pan prints
    [InlineData("411111******1111")]                                  // what the card platform returns
    [InlineData("card token ctok_8f3a1c2e9b7d4a01")]
    [InlineData("00-0af7651916cd43dd8448eb211c80319c-1234567890123456-01")]   // a traceparent whose span ID is all digits
    [InlineData("trace 3f2504e0-4f89-11d3-9a0c-0305e82c3301 span 123456789012-")]
    [InlineData("id a1234567890123")]                                 // touches a letter
    [InlineData("id 1234567890123b")]
    [InlineData("order_1234567890123")]
    [InlineData("12345678901")]                                       // 11 digits
    [InlineData("12345678901234567890")]                              // 20 digits
    [InlineData("took 1234567890123.5 ms")]                           // a decimal
    [InlineData("at 2026-12-04T01:02:03.1234567Z")]
    [InlineData("Request finished HTTP/1.1 POST http://localhost/v1/cards/lock - 200 - application/json 87.2342ms")]
    [InlineData("access token eyJhbGciOiJSUzI1NiJ9.eyJzdWIiOiJ4In0.c2lnbmF0dXJl")]   // a JWT has three parts
    public void Find_OrdinaryText_FindsNothing(string message)
    {
        Assert.Empty(Find(Entry(message), TheNumber));
    }

    [Theory]
    [Trait("AC", "PAN-01")]
    [InlineData("")]
    [InlineData("4111")]
    [InlineData("not-a-jwe")]
    [InlineData("12345678901")]     // one short of MinSecretLength
    public void Find_SecretShorterThanTheShortestCardNumber_IsNotLookedFor(string secret)
    {
        // A value like this is in some log by chance, so a scan for it would fail for no reason.
        Assert.Empty(Find(Entry($"port 4111, and the text {secret}, and an empty one: "), Secret.Pan(secret)));
    }

    // ---- What the scan itself says ----

    [Fact]
    [Trait("AC", "PAN-01")]
    public void Find_Leak_DescribesWhereAndNeverWhat()
    {
        var found = LeakScan.Find(
            [Entry($"card {Number} failed", new Exception($"x {Jwe}"), [$"pan={Number}"])],
            [Secret.Pan(Number), Secret.Jwe(Jwe)],
            ("response body", Number));

        Assert.NotEmpty(found);
        Assert.All(found, line =>
        {
            Assert.DoesNotContain(Number, line);
            Assert.DoesNotContain(Jwe, line);
            Assert.Contains("[secret]", line);
        });
    }

    [Fact]
    [Trait("AC", "PAN-01")]
    public void AssertNone_Leak_FailsAndNamesTheEntry()
    {
        var failure = Assert.Throws<XunitException>(() => LeakScan.AssertNone([Entry($"card {Number}")], TheNumber));

        Assert.Contains("log entry Information Some.Category #7", failure.Message);
        Assert.DoesNotContain(Number, failure.Message);
    }

    [Fact]
    [Trait("AC", "PAN-01")]
    public void AssertNone_NothingLeaked_DoesNotFail()
    {
        LeakScan.AssertNone([Entry("Card locked for partner-app"), Entry("Request finished")], TheNumber, ("response body", "{}"));
    }

    // ---- The capture that feeds the scan ----

    [Fact]
    [Trait("AC", "PAN-01")]
    public void Log_StateValueThatTheMessageDoesNotPrint_IsStillInTheCapturedEntry()
    {
        var logs = new TestLogCapture();
        var logger = new LoggerFactory([logs]).CreateLogger("Some.Category");

        // What a log sink such as a JSON formatter receives is the state, and the message is only one rendering of it.
        logger.Log(LogLevel.Trace, new EventId(3), new[] { KeyValuePair.Create("Hidden", (object?)Number) }, null, (_, _) => "nothing to see");

        var entry = Assert.Single(logs.Entries);
        Assert.DoesNotContain(Number, entry.Message);
        Assert.Contains(Number, entry.Everything);
        Assert.Single(LeakScan.Find(logs.Entries, TheNumber));
    }

    [Fact]
    [Trait("AC", "PAN-01")]
    public void Log_TemplateWithAnArgument_KeepsTheNamedValueNextToTheMessage()
    {
        var logs = new TestLogCapture();
        var logger = new LoggerFactory([logs]).CreateLogger("Some.Category");

        logger.LogWarning("Card {Action} for {CardToken}", "lock", "ctok_1");

        var entry = Assert.Single(logs.Entries);
        Assert.Equal("Card lock for ctok_1", entry.Message);
        Assert.Contains("Action=lock", entry.StateValues!);
        Assert.Contains("CardToken=ctok_1", entry.StateValues!);
    }

    [Fact]
    [Trait("AC", "PAN-01")]
    public void Log_Exception_IsCapturedWithItsInnerExceptions()
    {
        var logs = new TestLogCapture();
        var logger = new LoggerFactory([logs]).CreateLogger("Some.Category");

        logger.LogError(new InvalidOperationException("outer", new FormatException(Number)), "Failed");

        Assert.Contains(Number, Assert.Single(logs.Entries).Everything);
    }
}
