using CardControl.Api.Cards;

namespace CardControl.Api.Downstream;

/// <summary>
/// The bank's card platform. It works by card token only, and keeps the audit trail: every lock and unlock is
/// recorded against the initiating user the caller sends.
/// </summary>
public interface ICardPlatformClient
{
    /// <summary>
    /// Reads the card. The platform doesn't record a read in its audit trail, and a read is safe to repeat, so it is
    /// retried once. An unknown card token is a 404 <see cref="Errors.CardErrors.NotFound"/>.
    /// </summary>
    Task<CardPlatformCard> GetAsync(string cardToken, DownstreamBudget budget);

    /// <summary>
    /// Locks or unlocks the card. Never retried: the API can't tell whether a timed-out attempt was applied, and every
    /// attempt adds an audit entry (design D8). The platform's 409 and 422 are passed on with the same status and code.
    /// </summary>
    Task<CardPlatformCard> ChangeAsync(
        CardAction action, string cardToken, string initiatingUser, string channel, DownstreamBudget budget);
}
