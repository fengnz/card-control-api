using CardControl.Api.Errors;
using Microsoft.Extensions.Options;

namespace CardControl.Api.Entitlement;

/// <summary>
/// Decides which corporates a partner may act for (design §4.3). Partner and corporate are compared exactly
/// (ordinal), because a corporate ID is an opaque, case-sensitive identifier (design §8).
/// </summary>
public sealed class EntitlementPolicy : IEntitlementPolicy
{
    private readonly Dictionary<string, HashSet<string>> _enabled;

    public EntitlementPolicy(IOptions<PartnersSettings> settings)
    {
        // The settings were validated at startup: client IDs are unique and every list is well formed.
        _enabled = settings.Value.ToDictionary(
            partner => partner.ClientId,
            partner => new HashSet<string>(partner.AllowedCorporates, StringComparer.Ordinal),
            StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public void EnsureEnabled(string partner, string corporateId)
    {
        if (!_enabled.TryGetValue(partner, out var corporates) || !corporates.Contains(corporateId))
            throw new ApiException(
                StatusCodes.Status403Forbidden, ErrorCodes.CorporateNotEnabled, "The corporate isn't enabled for this partner", isRejection: true);
    }

    /// <inheritdoc />
    /// <remarks>
    /// The allow-list alone would let a partner act on any card by naming one of its own corporates, so both checks
    /// are needed (design §4.3).
    /// </remarks>
    public void EnsureOwns(string? cardCorporateId, string requestedCorporateId)
    {
        if (cardCorporateId is null || !string.Equals(cardCorporateId, requestedCorporateId, StringComparison.Ordinal))
            throw CardErrors.NotFound();
    }
}
