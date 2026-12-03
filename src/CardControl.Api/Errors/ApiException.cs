namespace CardControl.Api.Errors;

/// <summary>
/// An expected failure that becomes an error response: an HTTP status and a machine-readable code (design §2).
/// The title and detail are sent to the caller, so they must be fixed text. Never put card data, a token or any
/// caller input in them.
/// </summary>
public sealed class ApiException(int statusCode, string code, string title, string? detail = null, bool isRejection = false)
    : Exception(title)
{
    public int StatusCode { get; } = statusCode;

    public string Code { get; } = code;

    /// <summary>Names the rule that failed, never the value that failed it.</summary>
    public string? Detail { get; } = detail;

    /// <summary>
    /// True when this API itself refused the request: validation, decryption, the allow-list or the ownership check.
    /// Those never reach the card platform's audit trail, so they are logged as security events (design §4.4).
    /// False for a failure that came from a downstream service. This is stated, not worked out from the status:
    /// a 409 from the card platform is also a 4xx, but the platform records that attempt itself.
    /// </summary>
    public bool IsRejection { get; } = isRejection;
}
