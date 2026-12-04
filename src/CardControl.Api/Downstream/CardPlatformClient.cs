using System.Net;
using CardControl.Api.Cards;
using CardControl.Api.Errors;

namespace CardControl.Api.Downstream;

/// <summary>
/// The bank's card platform. It works by card token only, and keeps the audit trail: every lock and unlock is
/// recorded against the initiating user this client sends.
/// </summary>
public sealed class CardPlatformClient(HttpClient http)
{
    /// <summary>
    /// Reads the card. The platform doesn't record a read in its audit trail. An unknown card token is a 404
    /// <see cref="CardErrors.NotFound"/>; any other failure is the stopgap 502 until step 7.
    /// </summary>
    public Task<CardPlatformCard> GetAsync(string cardToken, CancellationToken cancellationToken) =>
        DownstreamErrors.ReadAsync<CardPlatformCard>(
            () => http.GetAsync($"cards/{Uri.EscapeDataString(cardToken)}", cancellationToken),
            cancellationToken,
            onFailure: (failure, _) => Task.FromResult(failure.StatusCode == HttpStatusCode.NotFound ? CardErrors.NotFound() : null));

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

/// <summary>
/// The card as the card platform returns it. Only what this API uses is read. <c>CorporateId</c> can be null: a card
/// with no corporate belongs to nobody.
/// </summary>
public sealed record CardPlatformCard(string? Status, string? MaskedPan, DateTimeOffset? UpdatedAt, string? CorporateId = null);
