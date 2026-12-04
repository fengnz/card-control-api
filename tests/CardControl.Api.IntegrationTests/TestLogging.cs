using Microsoft.AspNetCore.Hosting;

namespace CardControl.Api.IntegrationTests;

public static class TestLogging
{
    /// <summary>
    /// Keeps warnings and errors but drops the per-request and lifetime chatter that every in-process
    /// host would otherwise write to the console during <c>dotnet test</c>.
    /// </summary>
    public static IWebHostBuilder Quiet(this IWebHostBuilder builder) =>
        builder.UseSetting("Logging:LogLevel:Default", "Warning");
}
