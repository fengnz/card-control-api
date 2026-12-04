using Microsoft.AspNetCore.Hosting;

namespace CardControl.Api.IntegrationTests;

public static class TestLogging
{
    /// <summary>
    /// Set it (for example <c>TEST_LOG_LEVEL=Warning dotnet test</c>) to bring the console output of the test hosts back
    /// when debugging a failing test.
    /// </summary>
    public const string LevelVariable = "TEST_LOG_LEVEL";

    /// <summary>
    /// Keeps the console of an in-process host empty. Many tests expect the API to log an error or a warning: the
    /// startup tests start it with bad settings on purpose, the 500 test throws, and every rejected request is a
    /// security event. Printed, those look like a broken run to anyone who types <c>dotnet test</c>. The tests that
    /// check a log entry read it from <see cref="TestLogCapture"/>, which records at Information and above whatever the
    /// console level is, so nothing they assert on is lost.
    /// </summary>
    public static IWebHostBuilder Quiet(this IWebHostBuilder builder) =>
        builder.UseSetting(
            "Logging:LogLevel:Default",
            Environment.GetEnvironmentVariable(LevelVariable) is { Length: > 0 } level ? level : "None");
}
