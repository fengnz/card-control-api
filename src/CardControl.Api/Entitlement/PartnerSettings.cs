using Microsoft.Extensions.Options;

namespace CardControl.Api.Entitlement;

/// <summary>One partner and the corporates it may act for (design §4.3).</summary>
public sealed class PartnerSettings
{
    /// <summary>The partner's client ID, which is the <c>azp</c> claim of its tokens.</summary>
    public string ClientId { get; set; } = "";

    public List<string> AllowedCorporates { get; set; } = [];
}

/// <summary>The partners this API serves. Bound from the <c>Partners</c> section, a list (design §6).</summary>
public sealed class PartnersSettings : List<PartnerSettings>
{
    public const string SectionName = "Partners";
}

/// <summary>
/// Stops the app at startup, naming the setting, when the partners are missing or malformed. The base settings
/// file has no partners, so a deployment that forgets them fails here instead of denying every request.
/// </summary>
public sealed class PartnersSettingsValidator : IValidateOptions<PartnersSettings>
{
    public const int MaxClientIdLength = 128;
    public const int MaxCorporateIdLength = 64; // the same limit as the request's corporateId (design §2)

    public ValidateOptionsResult Validate(string? name, PartnersSettings options)
    {
        var failures = new List<string>();

        if (options.Count == 0)
            failures.Add($"{PartnersSettings.SectionName} needs at least one partner, for example "
                + $"{PartnersSettings.SectionName}:0:ClientId and {PartnersSettings.SectionName}:0:AllowedCorporates:0.");

        var clientIds = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < options.Count; i++)
        {
            var partner = options[i];
            var prefix = $"{PartnersSettings.SectionName}:{i}";

            if (string.IsNullOrWhiteSpace(partner.ClientId) || partner.ClientId.Length > MaxClientIdLength || partner.ClientId.Any(char.IsControl))
                failures.Add($"{prefix}:{nameof(partner.ClientId)} is required, at most {MaxClientIdLength} characters, with no control characters.");
            else if (!clientIds.Add(partner.ClientId))
                failures.Add($"{prefix}:{nameof(partner.ClientId)} '{partner.ClientId}' is used more than once.");

            if (partner.AllowedCorporates.Count == 0)
                failures.Add($"{prefix}:{nameof(partner.AllowedCorporates)} needs at least one corporate.");

            var corporates = new HashSet<string>(StringComparer.Ordinal);
            for (var j = 0; j < partner.AllowedCorporates.Count; j++)
            {
                var corporate = partner.AllowedCorporates[j];
                var setting = $"{prefix}:{nameof(partner.AllowedCorporates)}:{j}";

                if (string.IsNullOrWhiteSpace(corporate) || corporate.Length > MaxCorporateIdLength || corporate.Any(char.IsControl))
                    failures.Add($"{setting} is required, at most {MaxCorporateIdLength} characters, with no control characters.");
                else if (!corporates.Add(corporate))
                    failures.Add($"{setting} '{corporate}' is listed more than once.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
