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
/// </remarks>
public sealed class JweDecryptor(JweKeyStore keys)
{
    private const string Algorithm = "RSA-OAEP-256";
    private const string Encryption = "A256GCM";
    private const int ContentKeyBytes = 32;
    private const int IvBytes = 12;
    private const int TagBytes = 16;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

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
        var kid = ReadHeader(Base64Url.DecodeFromChars(encodedHeader));
        if (!keys.TryGetKey(kid, out var key))
            throw new InvalidJweException();

        var encryptedKey = Base64Url.DecodeFromChars(parts[1]);
        var iv = Base64Url.DecodeFromChars(parts[2]);
        var ciphertext = Base64Url.DecodeFromChars(parts[3]);
        var tag = Base64Url.DecodeFromChars(parts[4]);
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

            return StrictUtf8.GetString(plaintext);
        }
        finally
        {
            if (contentKey is not null)
                CryptographicOperations.ZeroMemory(contentKey);
            if (plaintext is not null)
                CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    /// <summary>Checks <c>alg</c> and <c>enc</c> and returns the <c>kid</c>.</summary>
    private static string ReadHeader(byte[] headerJson)
    {
        using var header = JsonDocument.Parse(headerJson);
        var root = header.RootElement;

        if (root.ValueKind != JsonValueKind.Object
            || ReadString(root, "alg") != Algorithm
            || ReadString(root, "enc") != Encryption)
            throw new InvalidJweException();

        return ReadString(root, "kid") ?? throw new InvalidJweException();
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private sealed class InvalidJweException : Exception;
}
