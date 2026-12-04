using System.Buffers;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CardControl.Api.Errors;

namespace CardControl.Api.Security.Jwe;

/// <summary>
/// Decrypts the partner's compact JWE (RFC 7516): <c>alg</c> RSA-OAEP-256, <c>enc</c> A256GCM. Implemented with
/// .NET's <see cref="RSA"/> and <see cref="AesGcm"/> (design decision D2).
/// </summary>
/// <remarks>
/// Every failure is the same <see cref="ErrorCodes.InvalidEncryptedPan"/> with no detail, so error responses
/// can't be used to probe the key. The content key and the decrypted bytes are wiped as soon as they are used.
/// Whether what came out is a card number is not decided here: see <see cref="Cards.PanFormat"/>.
/// </remarks>
public sealed class JweDecryptor(JweKeyStore keys)
{
    private const string Algorithm = "RSA-OAEP-256";
    private const string Encryption = "A256GCM";
    private const int ContentKeyBytes = 32;
    private const int IvBytes = 12;
    private const int TagBytes = 16;

    private static readonly SearchValues<char> Base64UrlAlphabet =
        SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_");

    /// <summary>Returns the decrypted PAN. The caller must never log it.</summary>
    public string Decrypt(string compactJwe)
    {
        try
        {
            return DecryptCore(compactJwe);
        }
        catch (Exception ex) when (ex is InvalidJweException or FormatException or CryptographicException
                                       or JsonException or ArgumentException)
        {
            // Deliberately not chained or logged: nothing about why it failed goes to the caller.
            throw new ApiException(
                StatusCodes.Status400BadRequest, ErrorCodes.InvalidEncryptedPan, "The encrypted PAN can't be decrypted", isRejection: true);
        }
    }

    private string DecryptCore(string compactJwe)
    {
        var parts = compactJwe.Split('.');
        if (parts.Length != 5)
            throw new InvalidJweException();

        var encodedHeader = parts[0];
        var kid = ReadHeader(Decode(encodedHeader));
        if (!keys.TryGetKey(kid, out var key))
            throw new InvalidJweException();

        var encryptedKey = Decode(parts[1]);
        var iv = Decode(parts[2]);
        var ciphertext = Decode(parts[3]);
        var tag = Decode(parts[4]);
        // AesGcm refuses these sizes too (with an exception that is caught below), so no test can tell this line
        // from its absence. It is here so the sizes are stated next to the others and not left to a library detail.
        if (iv.Length != IvBytes || tag.Length != TagBytes)
            throw new InvalidJweException();

        byte[]? contentKey = null;
        byte[]? plaintext = null;
        try
        {
            contentKey = key.UnwrapContentKey(encryptedKey);
            if (contentKey.Length != ContentKeyBytes)
                throw new InvalidJweException();

            // The additional authenticated data is the encoded protected header exactly as received.
            plaintext = new byte[ciphertext.Length];
            using var aes = new AesGcm(contentKey, TagBytes);
            aes.Decrypt(iv, ciphertext, tag, plaintext, Encoding.ASCII.GetBytes(encodedHeader));

            // Not strict on purpose. The tag has authenticated these bytes, so refusing bad UTF-8 would not protect the
            // key; it would only blame the JWE when the partner encoded the number wrongly (UTF-16, say). Bad bytes
            // become U+FFFD, which is never a digit, so the format check refuses the value as InvalidPan (D22).
            return Encoding.UTF8.GetString(plaintext);
        }
        finally
        {
            if (contentKey is not null)
                CryptographicOperations.ZeroMemory(contentKey);
            if (plaintext is not null)
                CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    /// <summary>
    /// Decodes one part, strictly: base64url without padding and without anything else (RFC 7515 section 2). .NET's
    /// decoder accepts <c>=</c> padding and skips white space, so a part with either would decode to the same bytes
    /// and the JWE would be accepted in a form the partner should never have sent.
    /// </summary>
    private static byte[] Decode(string part) =>
        part.AsSpan().ContainsAnyExcept(Base64UrlAlphabet) ? throw new InvalidJweException() : Base64Url.DecodeFromChars(part);

    /// <summary>
    /// Checks <c>alg</c> and <c>enc</c>, refuses a <c>zip</c> or <c>crit</c> header, and returns the <c>kid</c>.
    /// </summary>
    /// <remarks>
    /// <c>zip</c> would make the plaintext compressed, which this API doesn't decompress. <c>crit</c> lists extensions
    /// the recipient must understand, and this API understands none, so RFC 7516 says to reject the JWE. Either
    /// property is refused whatever its value, even <c>null</c>.
    /// </remarks>
    private static string ReadHeader(byte[] headerJson)
    {
        using var header = JsonDocument.Parse(headerJson);
        var root = header.RootElement;

        if (root.ValueKind != JsonValueKind.Object
            || ReadString(root, "alg") != Algorithm
            || ReadString(root, "enc") != Encryption
            || root.TryGetProperty("zip", out _)
            || root.TryGetProperty("crit", out _))
            throw new InvalidJweException();

        return ReadString(root, "kid") ?? throw new InvalidJweException();
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private sealed class InvalidJweException : Exception;
}
