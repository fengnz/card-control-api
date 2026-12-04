using Microsoft.Extensions.Options;

namespace CardControl.Api.Downstream;

/// <summary>The tokenisation API. Bound from the <c>Tokenisation</c> section (design §6).</summary>
public sealed class TokenisationSettings
{
    public const string SectionName = "Tokenisation";

    public string BaseUrl { get; set; } = "";

    /// <summary>How long one attempt may take. A retry is a second attempt, with its own timeout.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(3);
}

/// <summary>The card platform. Bound from the <c>CardPlatform</c> section (design §6).</summary>
public sealed class CardPlatformSettings
{
    public const string SectionName = "CardPlatform";

    public string BaseUrl { get; set; } = "";

    /// <summary>How long one attempt may take. A retry is a second attempt, with its own timeout.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(5);
}

/// <summary>What applies to every downstream call. Bound from the <c>Downstream</c> section (design §6).</summary>
public sealed class DownstreamSettings
{
    public const string SectionName = "Downstream";

    /// <summary>The most all downstream calls of one partner request may take together, retries included.</summary>
    public TimeSpan RequestBudget { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>The pause before the one retry of an idempotent call. Tests set it to zero.</summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromMilliseconds(200);
}

/// <summary>
/// Stops the app at startup when a downstream setting is missing or unusable. A base URL has to end with
/// <c>/</c>: without it, combining it with a relative path silently drops the last path segment (design §6). A
/// timeout or budget of zero would fail every call, and a very long one is the 100 s default this API replaces.
/// </summary>
public sealed class DownstreamSettingsValidator :
    IValidateOptions<TokenisationSettings>,
    IValidateOptions<CardPlatformSettings>,
    IValidateOptions<DownstreamSettings>
{
    public static readonly TimeSpan LongestTimeout = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan LongestRetryDelay = TimeSpan.FromSeconds(10);

    public ValidateOptionsResult Validate(string? name, TokenisationSettings options) =>
        Combine(
            ValidateBaseUrl($"{TokenisationSettings.SectionName}:{nameof(options.BaseUrl)}", options.BaseUrl),
            ValidateTimeout($"{TokenisationSettings.SectionName}:{nameof(options.Timeout)}", options.Timeout));

    public ValidateOptionsResult Validate(string? name, CardPlatformSettings options) =>
        Combine(
            ValidateBaseUrl($"{CardPlatformSettings.SectionName}:{nameof(options.BaseUrl)}", options.BaseUrl),
            ValidateTimeout($"{CardPlatformSettings.SectionName}:{nameof(options.Timeout)}", options.Timeout));

    public ValidateOptionsResult Validate(string? name, DownstreamSettings options)
    {
        var retryDelay = options.RetryDelay < TimeSpan.Zero || options.RetryDelay > LongestRetryDelay
            ? ValidateOptionsResult.Fail(
                $"{DownstreamSettings.SectionName}:{nameof(options.RetryDelay)} must be between zero and {LongestRetryDelay.TotalSeconds:0} seconds.")
            : ValidateOptionsResult.Success;

        return Combine(ValidateTimeout($"{DownstreamSettings.SectionName}:{nameof(options.RequestBudget)}", options.RequestBudget), retryDelay);
    }

    private static ValidateOptionsResult ValidateBaseUrl(string setting, string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return ValidateOptionsResult.Fail($"{setting} must be an absolute http(s) URL.");

        if (!value.EndsWith('/'))
            return ValidateOptionsResult.Fail($"{setting} must end with '/', otherwise part of its path is dropped when a request path is added.");

        return ValidateOptionsResult.Success;
    }

    private static ValidateOptionsResult ValidateTimeout(string setting, TimeSpan value) =>
        value <= TimeSpan.Zero || value > LongestTimeout
            ? ValidateOptionsResult.Fail($"{setting} must be greater than zero and at most {LongestTimeout.TotalMinutes:0} minutes.")
            : ValidateOptionsResult.Success;

    private static ValidateOptionsResult Combine(params ValidateOptionsResult[] results)
    {
        var failures = results.Where(r => r.Failed).SelectMany(r => r.Failures ?? []).ToList();
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
