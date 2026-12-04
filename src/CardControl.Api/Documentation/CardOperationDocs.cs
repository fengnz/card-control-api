using System.ComponentModel;
using CardControl.Api.Cards;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace CardControl.Api.Documentation;

/// <summary>
/// The shape of every error response, for the OpenAPI document only: the code builds the real one in
/// <see cref="Errors.ProblemResults"/>. Design §2.
/// </summary>
public sealed record ProblemDocument(
    [property: Description("A URI that identifies the problem type.")] string Type,
    [property: Description("A short summary of the problem.")] string Title,
    [property: Description("The HTTP status code.")] int Status,
    [property: Description("A machine-readable error code, for example InvalidRequest. Part of the contract.")] string Code,
    [property: Description("Identifies this request in the API's logs. Quote it when reporting a problem.")] string TraceId,
    [property: Description("What was wrong, when that helps. Names the rule, never the value. Often absent.")] string? Detail = null);

public static class CardOperationDocs
{
    /// <summary>
    /// Describes what the handlers read from the request themselves (so they can return this API's own errors):
    /// the <c>X-Initiating-User</c> header, the JSON body and the bearer token.
    /// </summary>
    public static TBuilder DescribeCardRequest<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.AddOpenApiOperationTransformer(async (operation, context, cancellationToken) =>
        {
            operation.Parameters ??= [];
            operation.Parameters.Add(new OpenApiParameter
            {
                Name = CardActionInputReader.InitiatingUserHeader,
                In = ParameterLocation.Header,
                Required = true,
                Description = "The person at the partner who started the action. Recorded in the audit trail. Sent exactly once.",
                Schema = new OpenApiSchema
                {
                    Type = JsonSchemaType.String,
                    MinLength = 1,
                    MaxLength = CardActionInputReader.MaxInitiatingUserLength,
                },
            });

            operation.RequestBody = new OpenApiRequestBody
            {
                Required = true,
                Content = new Dictionary<string, OpenApiMediaType>
                {
                    ["application/json"] = new()
                    {
                        Schema = await context.GetOrCreateSchemaAsync(typeof(CardActionRequest), parameterDescription: null, cancellationToken),
                    },
                },
            };

            operation.Security ??= [];
            operation.Security.Add(new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference(ApiDocumentation.BearerScheme, context.Document)] = [],
            });
        });

    /// <summary>
    /// The responses of lock and unlock: the summary, and every error in the shape of <see cref="ProblemDocument"/>.
    /// A change to the status codes in design §2 is made here too.
    /// </summary>
    public static RouteHandlerBuilder DescribeCardResponses(this RouteHandlerBuilder builder) =>
        builder
            .Produces<CardSummary>(StatusCodes.Status200OK)
            .ProducesApiProblem(StatusCodes.Status400BadRequest)
            .ProducesApiProblem(StatusCodes.Status401Unauthorized)
            .ProducesApiProblem(StatusCodes.Status403Forbidden)
            .ProducesApiProblem(StatusCodes.Status404NotFound)
            .ProducesApiProblem(StatusCodes.Status409Conflict)
            .ProducesApiProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesApiProblem(StatusCodes.Status500InternalServerError)
            .ProducesApiProblem(StatusCodes.Status502BadGateway)
            .ProducesApiProblem(StatusCodes.Status503ServiceUnavailable)
            .ProducesApiProblem(StatusCodes.Status504GatewayTimeout);

    private static RouteHandlerBuilder ProducesApiProblem(this RouteHandlerBuilder builder, int statusCode) =>
        builder.Produces<ProblemDocument>(statusCode, "application/problem+json");
}
