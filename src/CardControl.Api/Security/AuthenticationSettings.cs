using Microsoft.Extensions.Options;

namespace CardControl.Api.Security;

/// <summary>
/// How the API validates the partner's access token. Bound from the <c>Authentication</c> section (design §6).
/// </summary>
public sealed class AuthenticationSettings
{
    public const string SectionName = "Authentication";

    /// <summary>The identity provider. Its discovery document and signing keys are fetched from here.</summary>
    public string Authority { get; set; } = "";

    /// <summary>The audience this API's tokens are issued for, for example <c>api://card-control</c>.</summary>
    public string Audience { get; set; } = "";

    /// <summary>
    /// Tolerated difference between clocks. The default is 30 seconds: the framework's 5 minutes would
    /// accept tokens up to 5 minutes after they expire (design D6).
    /// </summary>
    public TimeSpan ClockSkew { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary>Stops the app at startup, instead of failing the first request, when the settings are wrong.</summary>
public sealed class AuthenticationSettingsValidator : IValidateOptions<AuthenticationSettings>
{
    public ValidateOptionsResult Validate(string? name, AuthenticationSettings options)
    {
        var failures = new List<string>();

        if (!Uri.TryCreate(options.Authority, UriKind.Absolute, out var authority)
            || authority.Scheme is not ("http" or "https"))
            failures.Add($"{AuthenticationSettings.SectionName}:{nameof(options.Authority)} must be an absolute http(s) URL.");

        if (string.IsNullOrWhiteSpace(options.Audience))
            failures.Add($"{AuthenticationSettings.SectionName}:{nameof(options.Audience)} is required.");

        if (options.ClockSkew < TimeSpan.Zero || options.ClockSkew > TimeSpan.FromMinutes(5))
            failures.Add($"{AuthenticationSettings.SectionName}:{nameof(options.ClockSkew)} must be between 00:00:00 and 00:05:00.");

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
