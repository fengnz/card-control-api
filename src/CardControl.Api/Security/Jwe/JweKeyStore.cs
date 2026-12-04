using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;

namespace CardControl.Api.Security.Jwe;

/// <summary>
/// The bank's JWE private keys, loaded once at startup and looked up by <c>kid</c>. In production the key
/// would live in Azure Key Vault, ideally with Key Vault unwrapping the content key so the private key
/// never leaves it (design §4.2).
/// </summary>
public sealed class JweKeyStore : IJweKeyStore, IDisposable
{
    private const int MinimumKeySizeInBits = 2048;

    private readonly Dictionary<string, JweKey> _keys = new(StringComparer.Ordinal);

    private JweKeyStore()
    {
    }

    public static string ResolvePath(string path, string contentRootPath) => Path.GetFullPath(path, contentRootPath);

    /// <summary>Loads every configured key. Throws, naming the setting, if one can't be used.</summary>
    public static JweKeyStore Load(JweSettings settings, string contentRootPath)
    {
        var store = new JweKeyStore();
        try
        {
            for (var i = 0; i < settings.Keys.Count; i++)
            {
                var setting = settings.Keys[i];
                var name = $"{JweSettings.SectionName}:Keys:{i}:{nameof(setting.PrivateKeyPath)}";

                var rsa = RSA.Create();
                try
                {
                    rsa.ImportFromPem(File.ReadAllText(ResolvePath(setting.PrivateKeyPath, contentRootPath)));
                    ProveItCanUnwrap(rsa);
                }
                catch (Exception ex) when (ex is ArgumentException or CryptographicException or IOException)
                {
                    rsa.Dispose();
                    // The key material is never part of the message, only the setting that points to it.
                    throw new InvalidOperationException($"{name}: the file is not a usable PKCS#8 RSA private key.", ex);
                }

                if (rsa.KeySize < MinimumKeySizeInBits)
                {
                    rsa.Dispose();
                    throw new InvalidOperationException($"{name}: the RSA key must be at least {MinimumKeySizeInBits} bits.");
                }

                store._keys.Add(setting.Kid, new JweKey(rsa));
            }

            return store;
        }
        catch
        {
            store.Dispose();
            throw;
        }
    }

    /// <summary>
    /// <c>ImportFromPem</c> also accepts a public key. That would load, and then every JWE would fail at request time
    /// as an undecryptable one, so the mistake is found at startup instead: a key that can't undo its own
    /// encryption isn't a private key. Also shows that OAEP with SHA-256, the padding the JWEs use, works with it.
    /// </summary>
    private static void ProveItCanUnwrap(RSA rsa)
    {
        var probe = RandomNumberGenerator.GetBytes(32);
        var unwrapped = rsa.Decrypt(rsa.Encrypt(probe, RSAEncryptionPadding.OaepSHA256), RSAEncryptionPadding.OaepSHA256);
        CryptographicOperations.ZeroMemory(probe);
        CryptographicOperations.ZeroMemory(unwrapped);
    }

    /// <inheritdoc />
    public bool TryGetKey(string kid, [MaybeNullWhen(false)] out IJweKey key)
    {
        if (_keys.TryGetValue(kid, out var value))
        {
            key = value;
            return true;
        }

        key = null;
        return false;
    }

    public void Dispose()
    {
        foreach (var key in _keys.Values)
            key.Dispose();
    }
}

/// <summary>One private key. RSA instances aren't guaranteed thread-safe, so unwrapping is serialised per key.</summary>
public sealed class JweKey(RSA rsa) : IJweKey, IDisposable
{
    private readonly Lock _gate = new();

    /// <inheritdoc />
    public byte[] UnwrapContentKey(byte[] encryptedKey)
    {
        lock (_gate)
            return rsa.Decrypt(encryptedKey, RSAEncryptionPadding.OaepSHA256);
    }

    public void Dispose() => rsa.Dispose();
}
