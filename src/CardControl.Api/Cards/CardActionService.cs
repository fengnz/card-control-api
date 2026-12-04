using CardControl.Api.Downstream;
using CardControl.Api.Entitlement;
using CardControl.Api.Security.Jwe;

namespace CardControl.Api.Cards;

/// <summary>Locks or unlocks a card for the partner: decrypt the PAN, exchange it for a card token, change the card.</summary>
/// <remarks>
/// Not here yet, by plan (design §10): downstream error mapping, timeouts and retries (step 7), and the <c>Pan</c>
/// type (step 8). Until those are done this API must not be exposed.
/// </remarks>
public sealed class CardActionService(
    EntitlementPolicy entitlement,
    JweDecryptor decryptor,
    TokenisationClient tokenisation,
    CardPlatformClient cardPlatform,
    ILogger<CardActionService> logger)
{
    public async Task<CardSummary> ExecuteAsync(
        CardAction action, CardActionInput input, string partner, CancellationToken cancellationToken)
    {
        // Before decrypting and before any downstream call: it is cheap and needs no card data (design §3, D5).
        entitlement.EnsureEnabled(partner, input.CorporateId);

        // The PAN lives only in this method and is only sent to the tokenisation API. Never log it.
        var pan = decryptor.Decrypt(input.EncryptedPan);
        PanFormat.EnsureValid(pan);
        var cardToken = await tokenisation.TokeniseAsync(pan, cancellationToken);

        // The allow-list says which corporates the partner may name. This says the card really belongs to the one it
        // named. The platform doesn't audit a read, and a card that fails here is never changed.
        var found = await cardPlatform.GetAsync(cardToken, cancellationToken);
        entitlement.EnsureOwns(found.CorporateId, input.CorporateId);

        // The channel is the authenticated partner, taken from the token and not from anything the caller sent.
        var card = await cardPlatform.ChangeAsync(action, cardToken, input.InitiatingUser, partner, cancellationToken);

        logger.LogInformation(
            "Card {Action} succeeded for partner {Partner}, corporate {CorporateId}, initiating user {InitiatingUser}, card token {CardToken}",
            action, partner, input.CorporateId, input.InitiatingUser, cardToken);

        return new CardSummary(card.Status!, card.MaskedPan!, card.UpdatedAt!.Value);
    }
}
