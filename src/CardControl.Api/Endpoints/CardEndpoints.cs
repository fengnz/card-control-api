using CardControl.Api.Cards;
using CardControl.Api.Documentation;
using CardControl.Api.Errors;
using CardControl.Api.Security;

namespace CardControl.Api.Endpoints;

public static class CardEndpoints
{
    public static IEndpointRouteBuilder MapCardEndpoints(this IEndpointRouteBuilder app)
    {
        // No authorization metadata on purpose: the fallback policy protects these routes (design §4.1).
        var cards = app.MapGroup("/v1/cards")
            .WithTags("Cards")
            .DescribeCardRequest();

        cards.MapPost("/lock", (HttpContext context, ICardActionService service, ISecurityEvents events, CancellationToken cancellationToken) =>
                HandleAsync(CardAction.Lock, context, service, events, cancellationToken))
            .WithName("LockCard")
            .WithSummary("Lock a card")
            .WithDescription("Decrypts the PAN, exchanges it for a card token and locks the card.")
            .DescribeCardResponses();
        cards.MapPost("/unlock", (HttpContext context, ICardActionService service, ISecurityEvents events, CancellationToken cancellationToken) =>
                HandleAsync(CardAction.Unlock, context, service, events, cancellationToken))
            .WithName("UnlockCard")
            .WithSummary("Unlock a card")
            .WithDescription("Decrypts the PAN, exchanges it for a card token and unlocks the card.")
            .DescribeCardResponses();
        return app;
    }

    /// <summary>Internal, not private, so the unit tests can call it with substitutes for the service and the security events.</summary>
    internal static async Task<IResult> HandleAsync(
        CardAction action, HttpContext context, ICardActionService service, ISecurityEvents events, CancellationToken cancellationToken)
    {
        // The fallback policy has already required a non-blank azp claim, so this is the partner's client ID.
        var partner = context.User.FindFirst(PartnerClaims.AuthorizedParty)!.Value;

        CardActionInput? input = null;
        try
        {
            input = await CardActionInputReader.ReadAsync(context.Request, cancellationToken);
            var summary = await service.ExecuteAsync(action, input, partner, cancellationToken);
            return Results.Ok(summary);
        }
        catch (ApiException rejection) when (rejection.IsRejection)
        {
            // The exception handler still builds the response. This only records that the API refused the request.
            events.Rejected(context, partner, rejection, input);
            throw;
        }
    }
}
