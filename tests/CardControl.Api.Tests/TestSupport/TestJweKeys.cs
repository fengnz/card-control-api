using System.Security.Cryptography;
using CardControl.Api.Security.Jwe;

namespace CardControl.Api.Tests.TestSupport;

/// <summary>
/// A throwaway bank key pair for tests. The private key is written to a temporary PEM file, as the API reads it
/// in production, so <c>dotnet test</c> needs no <c>.dev-keys/</c> folder.
/// </summary>
public sealed class TestJweKeys : IDisposable
{
    public const string Kid = "bank-test-1";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "card-control-tests-" + Guid.NewGuid().ToString("N"));
    private readonly RSA _privateKey = RSA.Create(2048);

    public TestJweKeys()
    {
        Directory.CreateDirectory(_directory);
        PrivateKeyPath = Path.Combine(_directory, $"{Kid}.private.pem");
        File.WriteAllText(PrivateKeyPath, _privateKey.ExportPkcs8PrivateKeyPem());

        // What the partner has: only the public half.
        PublicKey = RSA.Create();
        PublicKey.ImportSubjectPublicKeyInfo(_privateKey.ExportSubjectPublicKeyInfo(), out _);
    }

    public string PrivateKeyPath { get; }

    public RSA PublicKey { get; }

    public JweSettings Settings => new() { Keys = [new JweKeySettings { Kid = Kid, PrivateKeyPath = PrivateKeyPath }] };

    public void Dispose()
    {
        PublicKey.Dispose();
        _privateKey.Dispose();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder is harmless.
        }
    }
}
