using CardControl.Api.Downstream;
using CardControl.Api.Entitlement;
using CardControl.Api.Security.Jwe;
using Microsoft.Extensions.Options;

namespace CardControl.Api.Cards;

/// <remarks>
/// Depends only on interfaces, so the order of the steps in design §3 is checked in unit tests with substitutes (D24).
/// The card number is a <see cref="Pan"/> from the decryption to the tokenisation call, so nothing here can print it.
/// </remarks>
public sealed class CardActionService(
    IEntitlementPolicy entitlement,
    IJweDecryptor decryptor,
    ITokenisationClient tokenisation,
    ICardPlatformClient cardPlatform,
    IOptions<DownstreamSettings> downstream,
    ILogger<CardActionService> logger) : ICardActionService
{
    /// <inheritdoc />
    public async Task<CardSummary> ExecuteAsync(
        CardAction action, CardActionInput input, string partner, CancellationToken cancellationToken)
    {
        // Before decrypting and before any downstream call: it is cheap and needs no card data (design §3, D5).
        entitlement.EnsureEnabled(partner, input.CorporateId);

        // The PAN lives only in this method and is only sent to the tokenisation API.
        var pan = decryptor.Decrypt(input.EncryptedPan);
        pan.EnsureValid();

        // One budget for every downstream call of this request, retries included (design §5).
        using var budget = new DownstreamBudget(cancellationToken, downstream.Value.RequestBudget);
        var cardToken = await tokenisation.TokeniseAsync(pan, budget);

        // The allow-list says which corporates the partner may name. This says the card really belongs to the one it
        // named. The platform doesn't audit a read, and a card that fails here is never changed.
        var found = await cardPlatform.GetAsync(cardToken, budget);
        entitlement.EnsureOwns(found.CorporateId, input.CorporateId);

        // The channel is the authenticated partner, taken from the token and not from anything the caller sent.
        var card = await cardPlatform.ChangeAsync(action, cardToken, input.InitiatingUser, partner, budget);

        // Not the initiating user: it is personal data, and the card platform's audit trail already records who made
        // this change. The card token and the time find that entry (design §4.5, D30).
        logger.LogInformation(
            "Card {Action} succeeded for partner {Partner}, corporate {CorporateId}, card token {CardToken}",
            action, partner, input.CorporateId, cardToken);

        return new CardSummary(card.Status!, card.MaskedPan!, card.UpdatedAt!.Value);
    }
}
