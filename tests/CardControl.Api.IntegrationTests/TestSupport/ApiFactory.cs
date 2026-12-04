using System.Net.Http.Headers;
using CardControl.Api.Downstream;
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

    public TestLogCapture Logs { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(EnvironmentName).Quiet();
        builder.ConfigureLogging(logging =>
        {
            logging.AddProvider(Logs);
            logging.AddFilter<TestLogCapture>(category: null, LogLevel.Information);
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

    /// <summary>Sends <paramref name="request"/> with a valid partner token unless <paramref name="token"/> says otherwise.</summary>
    public async Task<HttpResponseMessage> SendAsync(CardRequest request, TokenSpec? token = null)
    {
        using var client = CreatePartnerClient(token);
        using var message = request.ToMessage();
        return await client.SendAsync(message);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
            JweKeys.Dispose();
    }
}
