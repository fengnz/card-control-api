using System.Net.Http.Headers;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace CardControl.Api.Tests.TestSupport;

/// <summary>
/// Hosts the API in the test process in the Development environment, with the committed Development settings.
/// Only two things are replaced: the identity provider (<see cref="Tokens"/> is trusted instead) and the bank's
/// JWE key (<see cref="JweKeys"/>, because the dev key is generated locally and isn't committed). No network,
/// no running services, no <c>.dev-keys/</c>.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>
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

    public TestTokenIssuer Tokens { get; } = new();

    public TestJweKeys JweKeys { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development").Quiet();

        builder.ConfigureAppConfiguration(configuration =>
        {
            var settings = new Dictionary<string, string?>
            {
                [$"Jwe:Keys:0:{nameof(Security.Jwe.JweKeySettings.Kid)}"] = TestJweKeys.Kid,
                [$"Jwe:Keys:0:{nameof(Security.Jwe.JweKeySettings.PrivateKeyPath)}"] = JweKeys.PrivateKeyPath,
            };
            foreach (var (key, value) in _configurationOverrides)
                settings[key] = value;

            configuration.AddInMemoryCollection(settings);
        });

        builder.ConfigureTestServices(services =>
            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                // Replace the discovery document and JWKS fetch with a fixed issuer and the test signing key.
                var configuration = new OpenIdConnectConfiguration { Issuer = TestTokenIssuer.Issuer };
                configuration.SigningKeys.Add(Tokens.SigningKey);
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
            }));
    }

    public HttpClient CreateClientWithToken(string? token)
    {
        var client = CreateClient();
        if (token is not null)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
            JweKeys.Dispose();
    }
}
