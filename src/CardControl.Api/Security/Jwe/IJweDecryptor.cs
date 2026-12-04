using CardControl.Api.Cards;

namespace CardControl.Api.Security.Jwe;

/// <summary>Decrypts the partner's compact JWE into the <see cref="Pan"/> it carries.</summary>
public interface IJweDecryptor
{
    /// <summary>
    /// Returns what the JWE held, as a <see cref="Pan"/> that can't be printed in full. Every failure is the same 400
    /// <see cref="Errors.ErrorCodes.InvalidEncryptedPan"/> with no detail, so error responses can't be used to probe the key.
    /// Whether what came out is a card number is not decided here: see <see cref="PanFormat"/>.
    /// </summary>
    Pan Decrypt(string compactJwe);
}
