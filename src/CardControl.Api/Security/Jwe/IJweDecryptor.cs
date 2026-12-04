namespace CardControl.Api.Security.Jwe;

/// <summary>Decrypts the partner's compact JWE into the PAN it carries.</summary>
public interface IJweDecryptor
{
    /// <summary>
    /// Returns the decrypted PAN. The caller must never log it. Every failure is the same 400
    /// <see cref="Errors.ErrorCodes.InvalidEncryptedPan"/> with no detail, so error responses can't be used to probe the key.
    /// Whether what came out is a card number is not decided here: see <see cref="Cards.PanFormat"/>.
    /// </summary>
    string Decrypt(string compactJwe);
}
