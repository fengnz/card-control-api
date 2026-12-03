using CardControl.Api.Errors;

namespace CardControl.Api.Endpoints;

public static class CardEndpoints
{
    public static IEndpointRouteBuilder MapCardEndpoints(this IEndpointRouteBuilder app)
    {
        // No authorization metadata on purpose: the fallback policy protects these routes (design §4.1).
        var cards = app.MapGroup("/v1/cards");
        cards.MapPost("/lock", NotImplemented);
        cards.MapPost("/unlock", NotImplemented);
        return app;
    }

    // Temporary placeholder. Step 4 replaces it with the real lock and unlock flow.
    private static IResult NotImplemented(HttpContext context) =>
        ProblemResults.Create(context, StatusCodes.Status501NotImplemented, ErrorCodes.NotImplemented, "Not implemented");
}
