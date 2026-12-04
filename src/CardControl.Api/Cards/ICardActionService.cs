namespace CardControl.Api.Cards;

/// <summary>
/// Locks or unlocks a card for the partner: decrypt the PAN, exchange it for a card token, check that the card
/// belongs to the corporate the request named, change the card (design §3, steps 3 to 8).
/// </summary>
public interface ICardActionService
{
    /// <summary>
    /// Runs the steps in the order of design §3, stopping at the first that fails. Every expected failure is an
    /// <see cref="Errors.ApiException"/> whose <see cref="Errors.ApiException.IsRejection"/> says whether this API
    /// refused the request itself. A partner who disconnects cancels the downstream calls.
    /// </summary>
    /// <param name="partner">The authenticated partner (the token's <c>azp</c>): the audit channel and the allow-list key.</param>
    Task<CardSummary> ExecuteAsync(CardAction action, CardActionInput input, string partner, CancellationToken cancellationToken);
}
