using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace CardControl.Api.Documentation;

/// <summary>
/// The OpenAPI document and Swagger UI, for trying the API by hand. Development only: in any other environment
/// nothing here is registered or mapped, so "/healthz is the only anonymous route" stays true (design §2, D16).
/// </summary>
public static class ApiDocumentation
{
    public const string BearerScheme = "Bearer";
    private const string DocumentPath = "/openapi/v1.json";

    public static IServiceCollection AddApiDocumentation(this IServiceCollection services) =>
        services.AddOpenApi(options =>
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Info = new OpenApiInfo
                {
                    Title = "Card Control API",
                    Version = "v1",
                    Description = "Lets a partner lock and unlock corporate cards. Development only: get a token from the mock "
                                  + "identity provider and paste it into Authorize, then use Try it out.",
                };
                document.Components ??= new OpenApiComponents();
                document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
                document.Components.SecuritySchemes[BearerScheme] = new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.Http,
                    Scheme = "bearer",
                    BearerFormat = "JWT",
                    Description = "An access token with the CardControl.Write role: a client_credentials token for partner-app from "
                                  + "the mock identity provider at http://localhost:5090/oauth2/token (the request is in starter/README.md). "
                                  + "Paste the token only, without the word Bearer.",
                };
                return Task.CompletedTask;
            }));

    /// <summary>
    /// Swagger UI is middleware, so it must run before authorisation: the fallback policy also answers 401 for
    /// requests that match no endpoint, which includes the UI's static files.
    /// </summary>
    public static WebApplication UseApiDocumentationUi(this WebApplication app)
    {
        app.UseSwaggerUI(options =>
        {
            options.SwaggerEndpoint(DocumentPath, "Card Control API v1");
            // The pasted token is kept (in the browser's local storage) across a page reload, so trying the API
            // doesn't mean pasting it again every time. Development only, like everything here.
            options.EnablePersistAuthorization();
        });
        return app;
    }

    /// <summary>The document is an endpoint, so it is protected by the fallback policy unless marked anonymous.</summary>
    public static IEndpointRouteBuilder MapApiDocumentation(this IEndpointRouteBuilder app)
    {
        app.MapOpenApi().AllowAnonymous();
        return app;
    }
}
