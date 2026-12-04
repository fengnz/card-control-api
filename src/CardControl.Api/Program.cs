using CardControl.Api.Cards;
using CardControl.Api.Documentation;
using CardControl.Api.Entitlement;
using CardControl.Api.Endpoints;
using CardControl.Api.Errors;
using CardControl.Api.Security;
using CardControl.Api.Security.Jwe;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddErrorHandling();
builder.Services.AddPartnerAuthentication(builder.Environment);
builder.Services.AddJweDecryption();
builder.Services.AddEntitlement();
builder.Services.AddCardActions();
if (builder.Environment.IsDevelopment())
    builder.Services.AddApiDocumentation();

var app = builder.Build();

// Load the JWE private keys now, so a missing or unusable key stops the app at startup (design §6).
_ = app.Services.GetRequiredService<IJweKeyStore>();

app.UseExceptionHandler();

// Swagger UI is middleware, so it goes before authorisation. Development only (design §2).
if (app.Environment.IsDevelopment())
    app.UseApiDocumentationUi();

app.UseAuthentication();
app.UseAuthorization();

// Liveness probe. Anonymous by design: it has to answer without a token. Everything else is
// protected by the fallback policy.
app.MapGet("/healthz", () => Results.Ok(new { status = "ok" })).AllowAnonymous().ExcludeFromDescription();

app.MapCardEndpoints();

// The OpenAPI document: Development only (design §2).
if (app.Environment.IsDevelopment())
    app.MapApiDocumentation();

app.Run();

// Lets the test project host the API with WebApplicationFactory<Program>.
public partial class Program;
