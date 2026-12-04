using System.Net;
using System.Text;
using CardControl.Api.IntegrationTests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit.Sdk;

namespace CardControl.Api.IntegrationTests;

/// <summary>
/// The scan for a leaked PAN or JWE that every request through <see cref="ApiFactory.SendAsync"/> goes through
/// (PAN-01). <see cref="LeakScan"/> is tested on its own in the unit tests; these show that the host feeds it what it
/// needs, so a scan that read nothing can't pass for a clean run.
/// </summary>
public class PanScanTests
{
    private const string PlantedNumber = "4111111111111111";

    // ---- It has something to read ----

    [Fact]
    [Trait("AC", "PAN-01")]
    public async Task A_request_is_scanned_against_its_own_jwe_and_the_number_inside_it()
    {
        using var factory = new ApiFactory();
        var request = factory.RequestFor(TestPans.CorporateOneActive);

        using var response = await factory.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(Secret.Jwe(request.EncryptedPan!), factory.Secrets);
        Assert.Contains(Secret.Pan(TestPans.CorporateOneActive), factory.Secrets);
    }

    [Fact]
    [Trait("AC", "PAN-01")]
    public async Task A_number_that_is_not_a_card_number_is_known_exactly_as_it_was_sent()
    {
        using var factory = new ApiFactory();
        var request = factory.RequestFor(TestPans.CorporateOneActive) with
        {
            EncryptedPan = TestJwe.Encrypt("4111 1111 1111 1111", factory.JweKeys.PublicKey),
        };

        using var response = await factory.SendAsync(request);

        await response.IsProblemAsync(HttpStatusCode.BadRequest, "InvalidPan");
        Assert.Contains(Secret.Pan("4111 1111 1111 1111"), factory.Secrets);
    }

    [Fact]
    [Trait("AC", "PAN-01")]
    public async Task A_jwe_that_cannot_be_decrypted_is_known_as_itself_only()
    {
        using var factory = new ApiFactory();
        var request = factory.RequestFor(TestPans.CorporateOneActive) with { EncryptedPan = "this.is.not.a.jwe.at-all" };

        using var response = await factory.SendAsync(request);

        await response.IsProblemAsync(HttpStatusCode.BadRequest, "InvalidEncryptedPan");
        Assert.Equal([Secret.Jwe("this.is.not.a.jwe.at-all")], factory.Secrets);
    }

    [Fact]
    [Trait("AC", "PAN-01")]
    public async Task The_scan_reads_every_level_while_the_ordinary_capture_keeps_its_own()
    {
        using var factory = new ApiFactory();

        using var response = await factory.SendAsync(factory.RequestFor(TestPans.CorporateOneActive));

        Assert.Contains(factory.EveryLog.Entries, e => e.Level < LogLevel.Information);
        Assert.DoesNotContain(factory.Logs.Entries, e => e.Level < LogLevel.Information);
        Assert.Contains(factory.EveryLog.Entries, e => e.Category.StartsWith("Microsoft.AspNetCore"));
    }

    // ---- It fails when something leaks, at the test that caused it ----

    [Fact]
    [Trait("AC", "PAN-01")]
    public async Task A_number_logged_at_trace_fails_the_request_that_was_running()
    {
        using var factory = new ApiFactory();
        factory.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Planted").LogTrace("card {Pan}", PlantedNumber);

        var failure = await Assert.ThrowsAsync<XunitException>(() => factory.SendAsync(factory.RequestFor(PlantedNumber)));

        Assert.Contains("log entry Trace Planted", failure.Message);
        Assert.DoesNotContain(PlantedNumber, failure.Message);
        Assert.DoesNotContain(factory.Logs.Entries, e => e.Category == "Planted"); // the ordinary capture never saw it
    }

    [Fact]
    [Trait("AC", "PAN-01")]
    public async Task A_number_that_only_a_structured_value_holds_fails_the_request()
    {
        using var factory = new ApiFactory();
        factory.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Planted")
            .Log(LogLevel.Information, new EventId(5), new[] { KeyValuePair.Create("Pan", (object?)PlantedNumber) }, null, (_, _) => "Card locked");

        var failure = await Assert.ThrowsAsync<XunitException>(() => factory.SendAsync(factory.RequestFor(PlantedNumber)));

        Assert.Contains("structured value", failure.Message);
    }

    [Fact]
    [Trait("AC", "PAN-01")]
    public async Task A_number_in_an_exception_that_was_logged_fails_the_request()
    {
        using var factory = new ApiFactory();
        factory.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Planted")
            .LogError(new InvalidOperationException("outer", new FormatException(PlantedNumber)), "Failed");

        var failure = await Assert.ThrowsAsync<XunitException>(() => factory.SendAsync(factory.RequestFor(PlantedNumber)));

        Assert.Contains("exception", failure.Message);
    }

    [Fact]
    [Trait("AC", "PAN-01")]
    public async Task A_leak_is_reported_once_and_not_by_every_test_after_it()
    {
        using var factory = new ApiFactory();
        factory.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Planted").LogTrace("card {Pan}", PlantedNumber);
        await Assert.ThrowsAsync<XunitException>(() => factory.SendAsync(factory.RequestFor(PlantedNumber)));

        using var next = await factory.SendAsync(factory.RequestFor(TestPans.CorporateOneActive));

        Assert.Equal(HttpStatusCode.OK, next.StatusCode);
    }

    [Fact]
    [Trait("AC", "PAN-01")]
    public async Task A_number_in_a_response_body_or_header_fails_the_scan()
    {
        using var factory = new ApiFactory();
        factory.WatchFor(factory.RequestFor(PlantedNumber));

        using var inBody = new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent($"{{\"detail\":\"{PlantedNumber}\"}}", Encoding.UTF8, "application/json") };
        using var inHeader = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
        inHeader.Headers.TryAddWithoutValidation("Location", $"/cards/{PlantedNumber}");

        var body = await Assert.ThrowsAsync<XunitException>(() => factory.AssertNothingLeakedAsync(inBody));
        var header = await Assert.ThrowsAsync<XunitException>(() => factory.AssertNothingLeakedAsync(inHeader));

        Assert.Contains("response body", body.Message);
        Assert.Contains("response header Location", header.Message);
    }

    [Fact]
    [Trait("AC", "PAN-01")]
    public async Task A_response_that_holds_nothing_secret_passes_and_can_still_be_read()
    {
        using var factory = new ApiFactory();

        using var response = await factory.SendAsync(factory.RequestFor(TestPans.CorporateOneActive));

        // The scan read the body, and the test can read it again.
        Assert.Contains("maskedPan", await response.Content.ReadAsStringAsync());
    }

    // ---- The same scan in the Stubs layer ----

    [Fact]
    [Trait("AC", "PAN-01")]
    public async Task The_scan_runs_against_the_real_stubs_for_a_success_a_refused_number_and_a_refused_change()
    {
        using var factory = new StubbedApiFactory();

        using var success = await factory.SendAsync(factory.RequestFor(TestPans.CorporateOneActive));
        using var luhn = await factory.SendAsync(factory.RequestFor("4111111111111112"));
        using var alreadyLocked = await factory.SendAsync(factory.RequestFor(TestPans.CorporateOneLocked));

        Assert.Equal(HttpStatusCode.OK, success.StatusCode);
        await luhn.IsProblemAsync(HttpStatusCode.BadRequest, "InvalidPan");
        await alreadyLocked.IsProblemAsync(HttpStatusCode.Conflict, "CardAlreadyLocked");
        Assert.Contains(Secret.Pan("4111111111111112"), factory.Secrets);
        Assert.Equal(6, factory.Secrets.Count); // a JWE and a number for each of the three
        Assert.Contains(factory.EveryLog.Entries, e => e.Level < LogLevel.Information);
    }
}
