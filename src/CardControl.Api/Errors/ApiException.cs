namespace CardControl.Api.Errors;

/// <summary>
/// An expected failure that becomes an error response: an HTTP status and a machine-readable code (design §2).
/// The title and detail are sent to the caller, so they must be fixed text. Never put card data, a token or any
/// caller input in them.
/// </summary>
public sealed class ApiException(int statusCode, string code, string title, string? detail = null) : Exception(title)
{
    public int StatusCode { get; } = statusCode;

    public string Code { get; } = code;

    /// <summary>Names the rule that failed, never the value that failed it.</summary>
    public string? Detail { get; } = detail;
}
