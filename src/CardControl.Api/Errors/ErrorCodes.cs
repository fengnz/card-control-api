namespace CardControl.Api.Errors;

/// <summary>
/// Machine-readable <c>code</c> values in error responses. They are part of the contract (design §2).
/// </summary>
public static class ErrorCodes
{
    public const string Unauthorized = "Unauthorized";
    public const string Forbidden = "Forbidden";
    public const string InvalidEncryptedPan = "InvalidEncryptedPan";

    /// <summary>Temporary: used by the lock and unlock placeholders until step 4 implements them.</summary>
    public const string NotImplemented = "NotImplemented";
}
