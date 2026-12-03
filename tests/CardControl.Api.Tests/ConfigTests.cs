using CardControl.Api.Tests.TestSupport;

namespace CardControl.Api.Tests;

/// <summary>
/// Bad configuration must stop the app at startup, with a message that names the setting, instead of failing
/// the first request (design §6).
/// </summary>
public class ConfigTests
{
    [Fact]
    [Trait("AC", "CFG-03")]
    public void Startup_fails_when_the_private_key_file_is_missing()
    {
        using var factory = new ApiFactory(new Dictionary<string, string?>
        {
            ["Jwe:Keys:0:PrivateKeyPath"] = Path.Combine(Path.GetTempPath(), "card-control-no-such-key.pem"),
        });

        var message = StartupFailureMessage(factory);

        Assert.Contains("Jwe:Keys:0:PrivateKeyPath", message);
    }

    [Fact]
    [Trait("AC", "CFG-03")]
    public void Startup_fails_when_the_private_key_file_is_not_a_key()
    {
        var notAKey = Path.Combine(Path.GetTempPath(), $"card-control-not-a-key-{Guid.NewGuid():N}.pem");
        File.WriteAllText(notAKey, "this is not a PEM file");
        try
        {
            using var factory = new ApiFactory(new Dictionary<string, string?> { ["Jwe:Keys:0:PrivateKeyPath"] = notAKey });

            var message = StartupFailureMessage(factory);

            Assert.Contains("Jwe:Keys:0:PrivateKeyPath", message);
        }
        finally
        {
            File.Delete(notAKey);
        }
    }

    /// <summary>Starts the host, expects it to fail, and returns the messages of the whole exception chain.</summary>
    private static string StartupFailureMessage(ApiFactory factory)
    {
        var failure = Record.Exception(() => factory.CreateClient());

        Assert.NotNull(failure);

        var messages = new List<string>();
        for (var exception = failure; exception is not null; exception = exception.InnerException)
            messages.Add(exception.Message);
        return string.Join(Environment.NewLine, messages);
    }
}
