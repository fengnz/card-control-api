using CardControl.Api.Cards;

namespace CardControl.Api.Downstream;

/// <summary>
/// The bank's card platform. It works by card token only, and keeps the audit trail: every lock and unlock is
/// recorded against the initiating user this client sends.
/// </summary>
public sealed class CardPlatformClient(HttpClient http)
{
    public async Task<CardPlatformCard> ChangeAsync(
        CardAction action, string cardToken, string initiatingUser, string channel, CancellationToken cancellationToken)
    {
        var path = $"cards/{Uri.EscapeDataString(cardToken)}/{(action == CardAction.Lock ? "lock" : "unlock")}";

        var card = await DownstreamErrors.ReadAsync<CardPlatformCard>(
            () => http.PostAsJsonAsync(path, new ChangeRequest(initiatingUser, channel), cancellationToken),
            cancellationToken);

        return card.Status is null || card.MaskedPan is null || card.UpdatedAt is null
            ? throw DownstreamErrors.Unexpected()
            : card;
    }

    private sealed record ChangeRequest(string InitiatingUser, string Channel);
}

/// <summary>The card as the card platform returns it. Only what this API uses is read.</summary>
public sealed record CardPlatformCard(string? Status, string? MaskedPan, DateTimeOffset? UpdatedAt);
