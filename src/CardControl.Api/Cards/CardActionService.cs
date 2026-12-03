using CardControl.Api.Downstream;
using CardControl.Api.Security.Jwe;

namespace CardControl.Api.Cards;

/// <summary>Locks or unlocks a card for the partner: decrypt the PAN, exchange it for a card token, change the card.</summary>
/// <remarks>
/// Not here yet, by plan (design §10): the corporate allow-list and ownership check (step 5), the PAN format check
/// (step 6), downstream error mapping, timeouts and retries (step 7), and the <c>Pan</c> type (step 8). Until step 5
/// the <c>corporateId</c> is validated but not enforced, so this API must not be exposed before then.
/// </remarks>
public sealed class CardActionService(
    JweDecryptor decryptor,
    TokenisationClient tokenisation,
    CardPlatformClient cardPlatform,
    ILogger<CardActionService> logger)
{
    public async Task<CardSummary> ExecuteAsync(
        CardAction action, CardActionInput input, string partner, CancellationToken cancellationToken)
    {
        // The PAN lives only in this method and is only sent to the tokenisation API. Never log it.
        var pan = decryptor.Decrypt(input.EncryptedPan);
        var cardToken = await tokenisation.TokeniseAsync(pan, cancellationToken);

        // The channel is the authenticated partner, taken from the token and not from anything the caller sent.
        var card = await cardPlatform.ChangeAsync(action, cardToken, input.InitiatingUser, partner, cancellationToken);

        logger.LogInformation(
            "Card {Action} succeeded for partner {Partner}, corporate {CorporateId}, initiating user {InitiatingUser}, card token {CardToken}",
            action, partner, input.CorporateId, input.InitiatingUser, cardToken);

        return new CardSummary(card.Status!, card.MaskedPan!, card.UpdatedAt!.Value);
    }
}
