namespace CardControl.Api.Entitlement;

/// <summary>Decides which corporates a partner may act for (design §4.3).</summary>
public interface IEntitlementPolicy
{
    /// <summary>
    /// The partner must be configured and the corporate one of its enabled corporates, otherwise 403
    /// <see cref="Errors.ErrorCodes.CorporateNotEnabled"/>. One answer for both cases, so the response doesn't say which.
    /// </summary>
    void EnsureEnabled(string partner, string corporateId);

    /// <summary>
    /// The card's corporate, as the card platform has it, must be the corporate the request named. A card with no
    /// corporate never matches. Otherwise 404 <see cref="Errors.CardErrors.NotFound"/>.
    /// </summary>
    void EnsureOwns(string? cardCorporateId, string requestedCorporateId);
}
