using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace CardControl.Api.IntegrationTests.TestSupport;

public sealed record RecordedRequest(HttpMethod Method, string Path, string? Body);

/// <summary>
/// Stands in for both the tokenisation API and the card platform (the "Fakes" layer). It records every request
/// the API sends, so tests can assert on what went out, or that nothing did. By default it answers like a
/// healthy downstream. A test can replace the answer, for example to return an error or to throw.
/// </summary>
public sealed class FakeDownstream : HttpMessageHandler
{
    public const string CardToken = "ctok_fake";
    public const string DefaultCorporateId = "CORP-1001";

    private readonly Lock _gate = new();
    private readonly List<RecordedRequest> _requests = [];

    /// <summary>The corporate the fake card platform says the card belongs to. <c>null</c> is a card with no corporate.</summary>
    public string? CardCorporateId { get; set; } = DefaultCorporateId;

    /// <summary>
    /// Replaces the default answer. It runs after the request has been recorded. Returning <c>null</c> gives the
    /// default answer for that request, so a test can fail one call and leave the others healthy.
    /// </summary>
    public Func<HttpRequestMessage, HttpResponseMessage?>? Respond { get; set; }

    /// <summary>
    /// Like <see cref="Respond"/>, but it can take time or never finish. It gets the token of the request, so an
    /// answer that never comes ends when the API's timeout cancels the call. Wins over <see cref="Respond"/>.
    /// </summary>
    public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage?>>? RespondAsync { get; set; }

    public IReadOnlyList<RecordedRequest> Requests
    {
        get
        {
            lock (_gate)
                return [.. _requests];
        }
    }

    public void Reset()
    {
        lock (_gate)
            _requests.Clear();
        Respond = null;
        RespondAsync = null;
        CardCorporateId = DefaultCorporateId;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (_gate)
            _requests.Add(new RecordedRequest(request.Method, request.RequestUri!.AbsolutePath, body));

        var answer = RespondAsync is null ? Respond?.Invoke(request) : await RespondAsync(request, cancellationToken);
        return answer ?? HealthyAnswer(request);
    }

    /// <summary>What the tokenisation API answers for a valid PAN.</summary>
    public static HttpResponseMessage TokenResponse() => Json(new { cardToken = CardToken });

    /// <summary>
    /// An error as the starter stubs write it: Problem Details with the machine-readable <c>code</c>. A fake can
    /// put anything in <paramref name="detail"/>, for example the number it was sent.
    /// </summary>
    public static HttpResponseMessage Problem(HttpStatusCode status, string code, string detail) => new(status)
    {
        Content = new StringContent(
            JsonSerializer.Serialize(new { title = code, status = (int)status, detail, code }),
            Encoding.UTF8,
            "application/problem+json"),
    };

    /// <summary>What the card platform answers after a lock or unlock: the updated card.</summary>
    public static HttpResponseMessage CardResponse(string status, string? corporateId = DefaultCorporateId) => Json(new
    {
        cardToken = CardToken,
        corporateId,
        cardholderName = "Test Cardholder",
        maskedPan = "411111******1111",
        status,
        updatedAt = "2026-01-01T00:00:00+00:00",
    });

    private HttpResponseMessage HealthyAnswer(HttpRequestMessage request) =>
        (request.Method.Method, request.RequestUri!.AbsolutePath) switch
        {
            ("POST", "/tokens") => TokenResponse(),
            ("GET", $"/cards/{CardToken}") => CardResponse("Active", CardCorporateId),
            ("POST", $"/cards/{CardToken}/lock") => CardResponse("Locked", CardCorporateId),
            ("POST", $"/cards/{CardToken}/unlock") => CardResponse("Active", CardCorporateId),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };

    private static HttpResponseMessage Json(object body) => new() { Content = JsonContent.Create(body) };
}
