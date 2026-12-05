using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text;
using System.Text.Json;
using CardControl.Api.Errors;

namespace CardControl.Api.Cards;

/// <summary>What the partner sent, checked against the rules in design §2.</summary>
public sealed record CardActionInput(string InitiatingUser, string CorporateId, string EncryptedPan)
{
    /// <summary>
    /// Leaves the JWE and the initiating user out of what <see cref="object.ToString"/> prints, so logging the input
    /// can't show the card number's ciphertext or add a copy of personal data (design §4.5, D30).
    /// </summary>
    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"{nameof(CorporateId)} = {CorporateId}");
        return true;
    }
}

/// <summary>
/// The JSON body of a lock or unlock request. Unknown fields are ignored. The attributes only feed the OpenAPI
/// document; <see cref="CardActionInputReader"/> does the checking.
/// </summary>
public sealed record CardActionRequest(
    [property: Required]
    [property: MaxLength(CardActionInputReader.MaxCorporateIdLength)]
    [property: Description("The corporate the card belongs to, for example CORP-1001. Compared exactly, so it is case-sensitive.")]
    string? CorporateId,
    [property: Required]
    [property: MaxLength(CardActionInputReader.MaxEncryptedPanLength)]
    [property: Description("The card number encrypted for the bank, as a compact JWE (RSA-OAEP-256, A256GCM). The number is "
                           + "12 to 19 digits, as UTF-8, with no spaces or dashes. In Development, from the starter folder: "
                           + "dotnet run tools/jwe-tool.cs -- encrypt --key .dev-keys/bank-dev-1.public.pem <PAN>")]
    string? EncryptedPan);

/// <summary>
/// Reads and validates a lock or unlock request. Every failure is a 400 <see cref="ErrorCodes.InvalidRequest"/> in
/// this API's own error shape, and the detail names the rule that failed, never the value that failed it.
/// </summary>
public static class CardActionInputReader
{
    public const string InitiatingUserHeader = "X-Initiating-User";
    public const int MaxInitiatingUserLength = 128;
    public const int MaxCorporateIdLength = 64;
    public const int MaxEncryptedPanLength = 2048;

    public static async Task<CardActionInput> ReadAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        var initiatingUser = ReadInitiatingUser(request);
        var body = await ReadBodyAsync(request, cancellationToken);

        // Compared exactly later on (ordinal), so not trimmed here. No control characters, because a rejected value
        // is written to the security log and the console formatter doesn't escape a newline (design §4.7).
        if (string.IsNullOrWhiteSpace(body.CorporateId) || body.CorporateId.Length > MaxCorporateIdLength || body.CorporateId.Any(char.IsControl))
            throw Invalid($"'corporateId' is required, at most {MaxCorporateIdLength} characters, with no control characters.");

        if (string.IsNullOrEmpty(body.EncryptedPan) || body.EncryptedPan.Length > MaxEncryptedPanLength)
            throw Invalid($"'encryptedPan' is required and must be at most {MaxEncryptedPanLength} characters.");

        return new CardActionInput(initiatingUser, body.CorporateId, body.EncryptedPan);
    }

    private static string ReadInitiatingUser(HttpRequest request)
    {
        // Sent twice, ASP.NET Core would join the values ("alice,bob") and that would reach the audit trail.
        var values = request.Headers[InitiatingUserHeader];
        if (values.Count != 1)
            throw Invalid($"The {InitiatingUserHeader} header is required and must be sent exactly once.");

        var user = values[0]?.Trim();
        if (string.IsNullOrEmpty(user) || user.Length > MaxInitiatingUserLength || user.Any(char.IsControl))
            throw Invalid($"The {InitiatingUserHeader} header must be 1 to {MaxInitiatingUserLength} characters with no control characters.");

        return user;
    }

    private static async Task<CardActionRequest> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (!request.HasJsonContentType())
            throw Invalid("The request body must be JSON (Content-Type: application/json).");

        try
        {
            return await request.ReadFromJsonAsync<CardActionRequest>(cancellationToken)
                   ?? throw Invalid("The request body must be a JSON object.");
        }
        catch (JsonException)
        {
            // Not logged and not chained: the parser's message can quote part of the body.
            throw Invalid("The request body must be valid JSON with string fields 'corporateId' and 'encryptedPan'.");
        }
    }

    private static ApiException Invalid(string detail) =>
        new(StatusCodes.Status400BadRequest, ErrorCodes.InvalidRequest, "Invalid request", detail, isRejection: true);
}
