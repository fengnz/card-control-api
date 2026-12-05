using System.Text;
using System.Text.Json;

namespace CardControl.Api.IntegrationTests.TestSupport;

/// <summary>
/// A lock or unlock request as the partner sends it (design §2). The defaults are a well-formed request, and each
/// test changes only what it is about.
/// </summary>
public sealed record CardRequest
{
    public const string LockRoute = "/v1/cards/lock";
    public const string UnlockRoute = "/v1/cards/unlock";
    public const string InitiatingUserHeader = "X-Initiating-User";
    public const string DefaultUser = "jane.smith@acme.example";

    public string Route { get; init; } = LockRoute;

    /// <summary>One entry per header line. Empty sends no header, two entries send the header twice.</summary>
    public string[] InitiatingUser { get; init; } = [DefaultUser];

    /// <summary><c>null</c> leaves the field out of the body.</summary>
    public string? CorporateId { get; init; } = "CORP-1001";

    /// <summary><c>null</c> leaves the field out of the body. The default is not a valid JWE.</summary>
    public string? EncryptedPan { get; init; } = "not-a-real-jwe";

    /// <summary>Sent as the body instead of the JSON built from the two fields above.</summary>
    public string? RawBody { get; init; }

    public string ContentType { get; init; } = "application/json";

    public HttpRequestMessage ToMessage()
    {
        var message = new HttpRequestMessage(HttpMethod.Post, Route);

        foreach (var user in InitiatingUser)
            message.Headers.TryAddWithoutValidation(InitiatingUserHeader, user);

        message.Content = new StringContent(RawBody ?? BuildBody(), Encoding.UTF8, ContentType);
        return message;
    }

    private string BuildBody()
    {
        var body = new Dictionary<string, string>();
        if (CorporateId is not null)
            body["corporateId"] = CorporateId;
        if (EncryptedPan is not null)
            body["encryptedPan"] = EncryptedPan;
        return JsonSerializer.Serialize(body);
    }
}
