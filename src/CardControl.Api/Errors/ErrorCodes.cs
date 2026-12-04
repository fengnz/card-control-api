namespace CardControl.Api.Errors;

/// <summary>
/// Machine-readable <c>code</c> values in error responses. They are part of the contract (design §2).
/// </summary>
public static class ErrorCodes
{
    public const string Unauthorized = "Unauthorized";
    public const string Forbidden = "Forbidden";
    public const string CorporateNotEnabled = "CorporateNotEnabled";
    public const string CardNotFound = "CardNotFound";
    public const string CardAlreadyLocked = "CardAlreadyLocked";
    public const string CardNotLocked = "CardNotLocked";
    public const string CardCancelled = "CardCancelled";
    public const string InvalidRequest = "InvalidRequest";
    public const string InvalidEncryptedPan = "InvalidEncryptedPan";
    public const string InvalidPan = "InvalidPan";
    public const string DownstreamError = "DownstreamError";
    public const string DownstreamUnavailable = "DownstreamUnavailable";
    public const string DownstreamTimeout = "DownstreamTimeout";
    public const string InternalError = "InternalError";
}
