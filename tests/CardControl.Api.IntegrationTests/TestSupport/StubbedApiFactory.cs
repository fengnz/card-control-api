extern alias CardPlatformStub;
extern alias TokenisationStub;

using CardControl.Api.Downstream;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace CardControl.Api.IntegrationTests.TestSupport;

/// <summary>
/// The API wired to the real starter stubs, hosted in the test process (the "Stubs" layer, design D10). Seed data,
/// the audit trail and fault injection are the real ones. Create one per test: every instance starts from fresh
/// seed data.
/// </summary>
public sealed class StubbedApiFactory : ApiFactory
{
    private readonly WebApplicationFactory<CardPlatformStub::CardStore> _cardPlatform = StubHost.CreateCardPlatform();
    private readonly WebApplicationFactory<TokenisationStub::TokenVault> _tokenisation = StubHost.CreateTokenisation();

    protected override void ConfigureDownstream(IServiceCollection services)
    {
        services.AddHttpClient<TokenisationClient>()
            .ConfigurePrimaryHttpMessageHandler(() => _tokenisation.Server.CreateHandler())
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan);
        services.AddHttpClient<CardPlatformClient>()
            .ConfigurePrimaryHttpMessageHandler(() => _cardPlatform.Server.CreateHandler())
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan);
    }

    /// <summary>A client for the card platform stub itself, for example to read its audit trail.</summary>
    public HttpClient CreateCardPlatformClient() => _cardPlatform.CreateClient();

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _cardPlatform.Dispose();
            _tokenisation.Dispose();
        }
    }
}
