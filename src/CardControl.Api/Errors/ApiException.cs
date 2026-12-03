namespace CardControl.Api.Errors;

/// <summary>
/// An expected failure that becomes an error response: an HTTP status and a machine-readable code (design §2).
/// The message is the response title, so it must never contain card data or other caller input.
/// </summary>
public sealed class ApiException(int statusCode, string code, string title) : Exception(title)
{
    public int StatusCode { get; } = statusCode;

    public string Code { get; } = code;
}
