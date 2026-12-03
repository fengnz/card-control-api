using CardControl.Api.Endpoints;
using CardControl.Api.Security;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddPartnerAuthentication(builder.Environment);

var app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();

// Liveness probe. Anonymous by design: it has to answer without a token. Everything else is
// protected by the fallback policy.
app.MapGet("/healthz", () => Results.Ok(new { status = "ok" })).AllowAnonymous();

app.MapCardEndpoints();

app.Run();

// Lets the test project host the API with WebApplicationFactory<Program>.
public partial class Program;
