using System.Net.Http.Headers;
using CardControl.Api.Downstream;
using CardControl.Api.Errors;
using CardControl.Api.Security.Jwe;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace CardControl.Api.IntegrationTests.TestSupport;

/// <summary>
/// Hosts the API in the test process in the Development environment, with the committed Development settings.
/// Three things are replaced: the identity provider (<see cref="Tokens"/> is trusted instead), the bank's JWE key
/// (<see cref="JweKeys"/>, because the dev key is generated locally and isn't committed, design D14), and the
/// downstream services (<see cref="Downstream"/> answers in their place). No network, no running services, no
/// <c>.dev-keys/</c>. <see cref="StubbedApiFactory"/> swaps the fake downstream for the real stubs.
/// </summary>
/// <remarks>
/// <see cref="SendAsync"/> also scans for a leak of the PAN (PAN-01) after every request: see <see cref="AssertNothingLeaked"/>.
/// Send a request that carries a PAN through it, so that the scan sees every scenario.
/// </remarks>
public class ApiFactory : WebApplicationFactory<Program>
{
    private readonly IReadOnlyDictionary<string, string?> _configurationOverrides;

    public ApiFactory() : this(new Dictionary<string, string?>())
    {
    }

    /// <summary>
    /// Extra configuration that wins over the settings files, for example a broken setting. Internal because
    /// xUnit class fixtures may only have one public constructor.
    /// </summary>
    internal ApiFactory(IReadOnlyDictionary<string, string?> configurationOverrides)
    {
        _configurationOverrides = configurationOverrides;
    }

    /// <summary>The hosting environment. Development unless a test is about another one.</summary>
    public string EnvironmentName { get; init; } = "Development";

    public TestTokenIssuer Tokens { get; } = new();

    public TestJweKeys JweKeys { get; } = new();

    public FakeDownstream Downstream { get; } = new();

    /// <summary>What the API logged, at Information and above.</summary>
    public TestLogCapture Logs { get; } = new();

    /// <summary>
    /// What the API logged at every level down to Trace, framework categories included. Only the leak scan reads it:
    /// <see cref="Logs"/> keeps its own level, so no test that counts entries sees a different count.
    /// </summary>
    public TestLogCapture EveryLog { get; } = new();

    private readonly Lock _secretsGate = new();
    private readonly List<Secret> _secrets = [];
    private int _scanned;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(EnvironmentName).Quiet();
        builder.ConfigureLogging(logging =>
        {
            logging.AddProvider(Logs);
            logging.AddFilter<TestLogCapture>(category: null, LogLevel.Information);
            logging.AddProvider(new EveryLogProvider(EveryLog));
            logging.AddFilter<EveryLogProvider>(category: null, LogLevel.Trace);
        });

        builder.ConfigureAppConfiguration(configuration =>
        {
            var settings = new Dictionary<string, string?>
            {
                [$"Jwe:Keys:0:{nameof(Security.Jwe.JweKeySettings.Kid)}"] = TestJweKeys.Kid,
                [$"Jwe:Keys:0:{nameof(Security.Jwe.JweKeySettings.PrivateKeyPath)}"] = JweKeys.PrivateKeyPath,
                // A retry doesn't wait in tests. The delay itself is tested in the unit tests.
                [$"Downstream:{nameof(DownstreamSettings.RetryDelay)}"] = "00:00:00",
            };
            foreach (var (key, value) in _configurationOverrides)
                settings[key] = value;

            configuration.AddInMemoryCollection(settings);
        });

        builder.ConfigureTestServices(services =>
        {
            ConfigureDownstream(services);

            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                // Replace the discovery document and JWKS fetch with a fixed issuer and the test signing key.
                var configuration = new OpenIdConnectConfiguration { Issuer = TestTokenIssuer.Issuer };
                configuration.SigningKeys.Add(Tokens.SigningKey);
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
            });
        });
    }

    /// <summary>Routes both downstream clients to <see cref="Downstream"/>. The base addresses stay as configured.</summary>
    protected virtual void ConfigureDownstream(IServiceCollection services)
    {
        services.AddHttpClient<ITokenisationClient, TokenisationClient>()
            .ConfigurePrimaryHttpMessageHandler(() => Downstream)
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan);
        services.AddHttpClient<ICardPlatformClient, CardPlatformClient>()
            .ConfigurePrimaryHttpMessageHandler(() => Downstream)
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan);
    }

    public HttpClient CreateClientWithToken(string? token)
    {
        var client = CreateClient();
        if (token is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    /// <summary>A client carrying a valid token for <c>partner-app</c>, which holds the <c>CardControl.Write</c> role.</summary>
    public HttpClient CreatePartnerClient(TokenSpec? token = null) => CreateClientWithToken(Tokens.Create(token));

    /// <summary>A JWE of <paramref name="pan"/>, encrypted for this host's bank key as the partner would.</summary>
    public string EncryptPan(string pan) => TestJwe.Encrypt(pan, JweKeys.PublicKey);

    /// <summary>A well-formed request for <paramref name="pan"/>, as <c>CORP-1001</c> and <c>jane.smith@acme.example</c>.</summary>
    public CardRequest RequestFor(string pan, string route = CardRequest.LockRoute) =>
        new() { Route = route, EncryptedPan = EncryptPan(pan) };

    /// <summary>
    /// Sends <paramref name="request"/> with a valid partner token unless <paramref name="token"/> says otherwise, and
    /// then checks that nothing leaked (<see cref="AssertNothingLeaked"/>), whatever the answer was.
    /// </summary>
    public async Task<HttpResponseMessage> SendAsync(CardRequest request, TokenSpec? token = null)
    {
        using var client = CreatePartnerClient(token);
        WatchFor(request);
        using var message = request.ToMessage();
        var response = await client.SendAsync(message);
        await AssertNothingLeakedAsync(response);
        return response;
    }

    /// <summary>
    /// Learns what the request carries that must never come out: its JWE, and the number inside it, which is read
    /// with this host's own decryptor so that a number a test built by hand is known too. A JWE that doesn't decrypt
    /// is only known as itself. For a test that sends a request without <see cref="SendAsync"/>.
    /// </summary>
    public void WatchFor(CardRequest request)
    {
        if (request.EncryptedPan is not { } jwe)
            return;

        var learned = new List<Secret> { Secret.Jwe(jwe) };
        try
        {
            learned.Add(Secret.Pan(Services.GetRequiredService<IJweDecryptor>().Decrypt(jwe).Reveal()));
        }
        catch (ApiException)
        {
            // Not a JWE this host can open, so there is no number inside to look for.
        }

        lock (_secretsGate)
            _secrets.AddRange(learned.Where(secret => !_secrets.Contains(secret)));
    }

    /// <summary>
    /// PAN-01: fails if anything this host has logged since the last check, at any level, holds a PAN or JWE it was
    /// sent or any number that looks like one: the message, the structured values and the whole exception of every
    /// entry (see <see cref="LeakScan"/>). Each entry is checked once, so a leak fails the test that caused it and not
    /// every test after it on the same host, and the secrets are kept for the life of the host.
    /// </summary>
    public void AssertNothingLeaked() => AssertNothingLeaked([]);

    /// <summary>
    /// <see cref="AssertNothingLeaked()"/>, and also the body and every header of <paramref name="response"/>.
    /// <see cref="SendAsync"/> does this for each response it returns.
    /// </summary>
    public async Task AssertNothingLeakedAsync(HttpResponseMessage response)
    {
        await response.Content.LoadIntoBufferAsync(); // the test reads the body again afterwards
        var body = await response.Content.ReadAsStringAsync();
        var headers = response.Headers.Concat(response.Content.Headers)
            .Select(header => ($"response header {header.Key}", string.Join(", ", header.Value)));

        AssertNothingLeaked([("response body", body), .. headers]);
    }

    private void AssertNothingLeaked((string Where, string Text)[] texts)
    {
        IReadOnlyList<LogEntry> fresh;
        lock (_secretsGate)
        {
            var entries = EveryLog.Entries;
            fresh = [.. entries.Skip(_scanned)];
            _scanned = entries.Count;
        }

        LeakScan.AssertNone(fresh, Secrets, texts);
    }

    /// <summary>What the scan looks for: the JWEs this host was sent and the numbers inside them (see <see cref="WatchFor"/>).</summary>
    public IReadOnlyList<Secret> Secrets
    {
        get
        {
            lock (_secretsGate)
                return [.. _secrets];
        }
    }

    /// <summary>A provider of its own type, so that it can have its own level (the filter is chosen by provider type).</summary>
    private sealed class EveryLogProvider(TestLogCapture inner) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => inner.CreateLogger(categoryName);

        public void Dispose()
        {
        }
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
            JweKeys.Dispose();
    }
}
