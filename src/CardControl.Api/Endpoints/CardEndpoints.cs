using CardControl.Api.Cards;
using CardControl.Api.Documentation;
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

        cards.MapPost("/lock", (HttpContext context, CardActionService service, CancellationToken cancellationToken) =>
                HandleAsync(CardAction.Lock, context, service, cancellationToken))
            .WithName("LockCard")
            .WithSummary("Lock a card")
            .WithDescription("Decrypts the PAN, exchanges it for a card token and locks the card.")
            .DescribeCardResponses();
        cards.MapPost("/unlock", (HttpContext context, CardActionService service, CancellationToken cancellationToken) =>
                HandleAsync(CardAction.Unlock, context, service, cancellationToken))
            .WithName("UnlockCard")
            .WithSummary("Unlock a card")
            .WithDescription("Decrypts the PAN, exchanges it for a card token and unlocks the card.")
            .DescribeCardResponses();
        return app;
    }

    private static async Task<IResult> HandleAsync(
        CardAction action, HttpContext context, CardActionService service, CancellationToken cancellationToken)
    {
        var input = await CardActionInputReader.ReadAsync(context.Request, cancellationToken);

        // The fallback policy has already required a non-blank azp claim, so this is the partner's client ID.
        var partner = context.User.FindFirst(PartnerClaims.AuthorizedParty)!.Value;

        var summary = await service.ExecuteAsync(action, input, partner, cancellationToken);
        return Results.Ok(summary);
    }
}
