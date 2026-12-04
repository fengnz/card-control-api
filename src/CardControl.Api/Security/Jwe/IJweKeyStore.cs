using System.Diagnostics.CodeAnalysis;

namespace CardControl.Api.Security.Jwe;

/// <summary>
/// The bank's JWE private keys, looked up by <c>kid</c>. The store owns its keys: a consumer never disposes either.
/// </summary>
public interface IJweKeyStore
{
    /// <summary>The key for <paramref name="kid"/>, compared exactly (ordinal). <c>false</c> when there is none.</summary>
    bool TryGetKey(string kid, [MaybeNullWhen(false)] out IJweKey key);
}

/// <summary>One private key, which unwraps the content key of a JWE.</summary>
public interface IJweKey
{
    /// <summary>Unwraps the encrypted content key (RSA-OAEP-256). Throws <see cref="System.Security.Cryptography.CryptographicException"/> if it can't.</summary>
    byte[] UnwrapContentKey(byte[] encryptedKey);
}
