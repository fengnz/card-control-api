var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

// Liveness probe. Anonymous by design: it has to answer without a token.
app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));

app.Run();

// Lets the test project host the API with WebApplicationFactory<Program>.
public partial class Program;
