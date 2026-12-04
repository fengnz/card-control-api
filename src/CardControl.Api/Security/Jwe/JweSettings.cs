using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace CardControl.Api.Security.Jwe;

/// <summary>The bank's private keys that partners encrypt PANs for. Bound from the <c>Jwe</c> section (design §6).</summary>
public sealed class JweSettings
{
    public const string SectionName = "Jwe";

    /// <summary>
    /// Keys are looked up by <c>kid</c>, so a new key can be added before the old one is retired (design §4.2).
    /// </summary>
    public List<JweKeySettings> Keys { get; set; } = [];
}

public sealed class JweKeySettings
{
    public string Kid { get; set; } = "";

    /// <summary>PKCS#8 PEM file. A relative path is resolved against the application's content root.</summary>
    public string PrivateKeyPath { get; set; } = "";
}

/// <summary>Stops the app at startup, naming the setting, when a key is missing or misconfigured.</summary>
public sealed partial class JweSettingsValidator(IHostEnvironment environment) : IValidateOptions<JweSettings>
{
    // The rule of starter/tools/jwe-tool.cs, which writes the kid into the JWE header. It ends with \z and not $,
    // because $ also matches before a final line break, so "kid\n" would have been accepted.
    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,64}\z")]
    private static partial Regex KidPattern();

    public ValidateOptionsResult Validate(string? name, JweSettings options)
    {
        var failures = new List<string>();

        if (options.Keys.Count == 0)
            failures.Add($"{JweSettings.SectionName}:Keys needs at least one key.");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < options.Keys.Count; i++)
        {
            var key = options.Keys[i];
            var prefix = $"{JweSettings.SectionName}:Keys:{i}";

            if (!KidPattern().IsMatch(key.Kid))
                failures.Add($"{prefix}:{nameof(key.Kid)} may only contain letters, digits, '.', '_' and '-' (max 64).");
            else if (!seen.Add(key.Kid))
                failures.Add($"{prefix}:{nameof(key.Kid)} '{key.Kid}' is used more than once.");

            if (string.IsNullOrWhiteSpace(key.PrivateKeyPath))
                failures.Add($"{prefix}:{nameof(key.PrivateKeyPath)} is required.");
            else if (!File.Exists(JweKeyStore.ResolvePath(key.PrivateKeyPath, environment.ContentRootPath)))
                failures.Add($"{prefix}:{nameof(key.PrivateKeyPath)}: no file at "
                    + $"'{JweKeyStore.ResolvePath(key.PrivateKeyPath, environment.ContentRootPath)}'. "
                    + "For local development create the key with: cd starter && dotnet run tools/jwe-tool.cs -- keygen");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
