using Microsoft.Extensions.Options;

namespace CardControl.Api.Downstream;

/// <summary>The tokenisation API. Bound from the <c>Tokenisation</c> section (design §6).</summary>
public sealed class TokenisationSettings
{
    public const string SectionName = "Tokenisation";

    public string BaseUrl { get; set; } = "";
}

/// <summary>The card platform. Bound from the <c>CardPlatform</c> section (design §6).</summary>
public sealed class CardPlatformSettings
{
    public const string SectionName = "CardPlatform";

    public string BaseUrl { get; set; } = "";
}

/// <summary>
/// Stops the app at startup when a downstream address is missing or malformed. A base URL has to end with
/// <c>/</c>: without it, combining it with a relative path silently drops the last path segment (design §6).
/// </summary>
public sealed class DownstreamSettingsValidator :
    IValidateOptions<TokenisationSettings>,
    IValidateOptions<CardPlatformSettings>
{
    public ValidateOptionsResult Validate(string? name, TokenisationSettings options) =>
        ValidateBaseUrl($"{TokenisationSettings.SectionName}:{nameof(options.BaseUrl)}", options.BaseUrl);

    public ValidateOptionsResult Validate(string? name, CardPlatformSettings options) =>
        ValidateBaseUrl($"{CardPlatformSettings.SectionName}:{nameof(options.BaseUrl)}", options.BaseUrl);

    private static ValidateOptionsResult ValidateBaseUrl(string setting, string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return ValidateOptionsResult.Fail($"{setting} must be an absolute http(s) URL.");

        if (!value.EndsWith('/'))
            return ValidateOptionsResult.Fail($"{setting} must end with '/', otherwise part of its path is dropped when a request path is added.");

        return ValidateOptionsResult.Success;
    }
}
