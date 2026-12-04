using System.Net;
using CardControl.Api.Cards;
using CardControl.Api.Errors;
using Microsoft.Extensions.Options;

namespace CardControl.Api.Downstream;

/// <summary>
/// The bank's card platform. It works by card token only, and keeps the audit trail: every lock and unlock is
/// recorded against the initiating user this client sends.
/// </summary>
public sealed class CardPlatformClient(HttpClient http, DownstreamCaller caller, IOptions<CardPlatformSettings> settings)
{
    private const string CardNotFoundCode = "CardNotFound";
    private const string CardAlreadyLockedCode = "CardAlreadyLocked";
    private const string CardNotLockedCode = "CardNotLocked";
    private const string CardCancelledCode = "CardCancelled";
    private const string InvalidRequestCode = "InvalidRequest";
    private const string ServiceUnavailableCode = "ServiceUnavailable";

    /// <summary>The error codes the card platform is known to send. Any other is logged as <c>Unrecognised</c>.</summary>
    private static readonly IReadOnlySet<string> RecognisedCodes = new HashSet<string>
    {
        CardNotFoundCode, CardAlreadyLockedCode, CardNotLockedCode, CardCancelledCode, InvalidRequestCode, ServiceUnavailableCode,
    };

    /// <summary>
    /// Reads the card. The platform doesn't record a read in its audit trail, and a read is safe to repeat, so it is
    /// retried once. An unknown card token is a 404 <see cref="CardErrors.NotFound"/>.
    /// </summary>
    public async Task<CardPlatformCard> GetAsync(string cardToken, DownstreamBudget budget)
    {
        var call = new DownstreamCall(
            Service: "card platform",
            Operation: "get card",
            AttemptTimeout: settings.Value.Timeout,
            Idempotent: true,
            Send: cancellationToken => SendAsync(HttpMethod.Get, $"cards/{Uri.EscapeDataString(cardToken)}", content: null, cancellationToken),
            RecognisedCodes: RecognisedCodes,
            Recognise: (status, _) => status == HttpStatusCode.NotFound ? CardErrors.NotFound() : null);

        return await caller.SendAsync<CardPlatformCard>(call, budget, _ => true);
    }

    /// <summary>
    /// What the card platform's answer to a lock or unlock means (design §5), or <c>null</c> for an answer this API
    /// doesn't know, which is a 502. A status counts only together with the code the platform gives for it: a 409
    /// with another code, or a 404 with none, isn't passed on. <paramref name="code"/> is <c>null</c> when the body
    /// had no code this client knows.
    /// </summary>
    public static ApiException? RecogniseChange(HttpStatusCode status, string? code) => (status, code) switch
    {
        (HttpStatusCode.NotFound, CardNotFoundCode) => CardErrors.NotFoundWhenChanging(),
        (HttpStatusCode.Conflict, CardAlreadyLockedCode) => CardErrors.AlreadyLocked(),
        (HttpStatusCode.Conflict, CardNotLockedCode) => CardErrors.NotLocked(),
        (HttpStatusCode.UnprocessableEntity, CardCancelledCode) => CardErrors.Cancelled(),
        (HttpStatusCode.BadRequest, InvalidRequestCode) => CardErrors.Internal(),
        _ => null,
    };

    /// <summary>
    /// Locks or unlocks the card. Never retried: the API can't tell whether a timed-out attempt was applied, and every
    /// attempt adds an audit entry (design D8). The platform's 409 and 422 are passed on with the same status and code.
    /// </summary>
    public async Task<CardPlatformCard> ChangeAsync(
        CardAction action, string cardToken, string initiatingUser, string channel, DownstreamBudget budget)
    {
        var path = $"cards/{Uri.EscapeDataString(cardToken)}/{(action == CardAction.Lock ? "lock" : "unlock")}";
        var call = new DownstreamCall(
            Service: "card platform",
            Operation: action == CardAction.Lock ? "lock card" : "unlock card",
            AttemptTimeout: settings.Value.Timeout,
            Idempotent: false,
            Send: cancellationToken => SendAsync(HttpMethod.Post, path, JsonContent.Create(new ChangeRequest(initiatingUser, channel)), cancellationToken),
            RecognisedCodes: RecognisedCodes,
            Recognise: RecogniseChange,
            OutcomeUnknownOnTimeout: true);

        return await caller.SendAsync<CardPlatformCard>(
            call, budget, card => card.Status is not null && card.MaskedPan is not null && card.UpdatedAt is not null);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };
        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    private sealed record ChangeRequest(string InitiatingUser, string Channel);
}

/// <summary>
/// The card as the card platform returns it. Only what this API uses is read. <c>CorporateId</c> can be null: a card
/// with no corporate belongs to nobody.
/// </summary>
public sealed record CardPlatformCard(string? Status, string? MaskedPan, DateTimeOffset? UpdatedAt, string? CorporateId = null);
