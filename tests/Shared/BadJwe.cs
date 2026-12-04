using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace CardControl.Api.Tests.Shared;

/// <summary>
/// Every way a partner's JWE can be wrong that the API must refuse with <c>InvalidEncryptedPan</c> (design §4.2,
/// acceptance criterion JWE-02). Defined once so the unit tests and the API tests can't drift apart.
/// </summary>
/// <remarks>
/// Each kind is wrong in one way only. Where a rule is about the header or a size, the JWE is otherwise
/// authenticated correctly (see <see cref="TestJwe.BuildParts"/>), so removing that rule from the decryptor makes the
/// JWE decrypt. The PAN inside is always <see cref="Pan"/>.
/// </remarks>
public static class BadJwe
{
    public const string Pan = "4111111111111111";

    private static readonly byte[] PanBytes = Encoding.ASCII.GetBytes(Pan);

    private static readonly SortedDictionary<string, Func<RSA, string>> Builders = Build();

    /// <summary>The names of the kinds, for a theory.</summary>
    public static IEnumerable<string> Kinds => Builders.Keys;

    public static TheoryData<string> KindData()
    {
        var data = new TheoryData<string>();
        foreach (var kind in Kinds)
            data.Add(kind);
        return data;
    }

    /// <summary>Builds the JWE of <paramref name="kind"/> for the bank's public key.</summary>
    public static string Create(string kind, RSA bankPublicKey) =>
        Builders.TryGetValue(kind, out var build)
            ? build(bankPublicKey)
            : throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown kind of bad JWE.");

    private static SortedDictionary<string, Func<RSA, string>> Build()
    {
        var kinds = new SortedDictionary<string, Func<RSA, string>>(StringComparer.Ordinal);

        // ---- Header rules: a correctly authenticated JWE whose header breaks one rule ----
        void Header(string kind, string headerJson) =>
            kinds.Add(kind, key => TestJwe.EncryptWithHeader(headerJson, PanBytes, key));

        Header("alg is RSA-OAEP", """{"alg":"RSA-OAEP","enc":"A256GCM","kid":"bank-test-1"}""");
        Header("alg is RSA1_5", """{"alg":"RSA1_5","enc":"A256GCM","kid":"bank-test-1"}""");
        Header("alg is dir", """{"alg":"dir","enc":"A256GCM","kid":"bank-test-1"}""");
        Header("alg is none", """{"alg":"none","enc":"A256GCM","kid":"bank-test-1"}""");
        Header("alg in lower case", """{"alg":"rsa-oaep-256","enc":"A256GCM","kid":"bank-test-1"}""");
        Header("alg missing", """{"enc":"A256GCM","kid":"bank-test-1"}""");
        Header("alg is not a string", """{"alg":256,"enc":"A256GCM","kid":"bank-test-1"}""");

        Header("enc is A128GCM", """{"alg":"RSA-OAEP-256","enc":"A128GCM","kid":"bank-test-1"}""");
        Header("enc is A256CBC-HS512", """{"alg":"RSA-OAEP-256","enc":"A256CBC-HS512","kid":"bank-test-1"}""");
        Header("enc in lower case", """{"alg":"RSA-OAEP-256","enc":"a256gcm","kid":"bank-test-1"}""");
        Header("enc missing", """{"alg":"RSA-OAEP-256","kid":"bank-test-1"}""");

        Header("kid missing", """{"alg":"RSA-OAEP-256","enc":"A256GCM"}""");
        Header("kid is null", """{"alg":"RSA-OAEP-256","enc":"A256GCM","kid":null}""");
        Header("kid is a number", """{"alg":"RSA-OAEP-256","enc":"A256GCM","kid":1}""");
        Header("kid is unknown", """{"alg":"RSA-OAEP-256","enc":"A256GCM","kid":"some-other-key"}""");
        Header("kid in upper case", """{"alg":"RSA-OAEP-256","enc":"A256GCM","kid":"BANK-TEST-1"}""");

        Header("zip is DEF", """{"alg":"RSA-OAEP-256","enc":"A256GCM","kid":"bank-test-1","zip":"DEF"}""");
        Header("zip is null", """{"alg":"RSA-OAEP-256","enc":"A256GCM","kid":"bank-test-1","zip":null}""");
        Header("crit lists an extension", """{"alg":"RSA-OAEP-256","enc":"A256GCM","kid":"bank-test-1","crit":["exp"],"exp":1}""");
        Header("crit is empty", """{"alg":"RSA-OAEP-256","enc":"A256GCM","kid":"bank-test-1","crit":[]}""");

        Header("header is a JSON array", "[]");
        Header("header is a JSON string", "\"RSA-OAEP-256\"");
        Header("header is JSON null", "null");
        Header("header is not JSON", """{"alg":"RSA-OAEP-256",""");
        Header("header is empty", "");

        // ---- Sizes: the content key, the IV and the tag ----
        void ContentKey(int length) =>
            kinds.Add($"content key is {length} bytes", key =>
                TestJwe.EncryptWithHeader(TestJwe.GoodHeader(), PanBytes, key, RandomNumberGenerator.GetBytes(length)));

        // 16 and 24 are sizes AES-GCM accepts, so only the API's own 32-byte rule refuses them.
        foreach (var length in new[] { 16, 24, 31, 33 })
            ContentKey(length);

        void Part(string kind, int index, Func<string[], RSA, string> change) =>
            kinds.Add(kind, key =>
            {
                var parts = TestJwe.BuildParts(TestJwe.GoodHeader(), PanBytes, key);
                parts[index] = change(parts, key);
                return string.Join('.', parts);
            });

        foreach (var length in new[] { 0, 11, 13 })
            Part($"IV is {length} bytes", 2, (parts, _) => Resize(parts[2], length));
        foreach (var length in new[] { 0, 15, 17 })
            Part($"tag is {length} bytes", 4, (parts, _) => Resize(parts[4], length));

        // ---- Crypto ----
        kinds.Add("encrypted for another key", _ =>
        {
            using var other = RSA.Create(2048);
            return TestJwe.EncryptWithHeader(TestJwe.GoodHeader(), PanBytes, other);
        });

        // Valid JSON with the same meaning as the header that was authenticated, but not the same bytes. Only the
        // tag check can refuse it, because the header is the additional authenticated data.
        Part("header re-encoded after encryption", 0, (parts, _) =>
            Base64Url.EncodeToString(Encoding.UTF8.GetBytes(" " + Encoding.UTF8.GetString(Base64Url.DecodeFromChars(parts[0])))));
        Part("encrypted key changed", 1, (parts, _) => FlipFirstCharacter(parts[1]));
        Part("IV changed", 2, (parts, _) => FlipFirstCharacter(parts[2]));
        Part("ciphertext changed", 3, (parts, _) => FlipFirstCharacter(parts[3]));
        Part("tag changed", 4, (parts, _) => FlipFirstCharacter(parts[4]));

        // ---- Structure: not five parts ----
        void Parts(string kind, int count) =>
            kinds.Add(kind, key =>
            {
                var parts = TestJwe.BuildParts(TestJwe.GoodHeader(), PanBytes, key);
                return count <= parts.Length
                    ? string.Join('.', parts.Take(count))
                    : string.Join('.', parts.Concat(Enumerable.Repeat("AAAA", count - parts.Length)));
            });

        Parts("1 part", 1);
        Parts("2 parts", 2);
        Parts("3 parts (a signed token has this shape)", 3);
        Parts("4 parts", 4);
        Parts("6 parts", 6);
        Part("encrypted key part is empty", 1, (_, _) => "");
        kinds.Add("five empty parts", _ => "....");

        // ---- base64url: each part must be strictly encoded ----
        string[] names = ["header", "encrypted key", "IV", "ciphertext", "tag"];
        for (var index = 0; index < names.Length; index++)
        {
            var i = index;
            Part($"{names[i]} has padding", i, (parts, _) => parts[i] + "=");
            Part($"{names[i]} has a space in it", i, (parts, _) => parts[i].Insert(parts[i].Length / 2, " "));
            Part($"{names[i]} has a line break at the end", i, (parts, _) => parts[i] + "\n");
            Part($"{names[i]} has a character outside the alphabet", i, (parts, _) => parts[i].Insert(parts[i].Length / 2, "é"));
            Part($"{names[i]} is one character", i, (_, _) => "A");
        }

        // The standard base64 alphabet. 256 bytes of RSA output almost always contain a '+' or '/'; try again if not.
        kinds.Add("encrypted key is standard base64 without padding", key =>
        {
            while (true)
            {
                var parts = TestJwe.BuildParts(TestJwe.GoodHeader(), PanBytes, key);
                var standard = Convert.ToBase64String(Base64Url.DecodeFromChars(parts[1])).TrimEnd('=');
                if (!standard.Contains('+') && !standard.Contains('/'))
                    continue;

                parts[1] = standard;
                return string.Join('.', parts);
            }
        });

        return kinds;
    }

    private static string FlipFirstCharacter(string base64Url) => (base64Url[0] == 'A' ? 'B' : 'A') + base64Url[1..];

    /// <summary>The same bytes cut short, or padded with zeros, to <paramref name="length"/> bytes.</summary>
    private static string Resize(string base64Url, int length)
    {
        var bytes = Base64Url.DecodeFromChars(base64Url);
        var resized = new byte[length];
        Array.Copy(bytes, resized, Math.Min(bytes.Length, length));
        return Base64Url.EncodeToString(resized);
    }
}
