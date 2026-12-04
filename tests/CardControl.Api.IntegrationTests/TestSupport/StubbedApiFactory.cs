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
    public StubbedApiFactory()
    {
    }

    /// <summary>Extra configuration that wins over the settings files, for example a short timeout.</summary>
    internal StubbedApiFactory(IReadOnlyDictionary<string, string?> configurationOverrides) : base(configurationOverrides)
    {
    }

    private readonly WebApplicationFactory<CardPlatformStub::CardStore> _cardPlatform = StubHost.CreateCardPlatform();
    private readonly WebApplicationFactory<TokenisationStub::TokenVault> _tokenisation = StubHost.CreateTokenisation();

    protected override void ConfigureDownstream(IServiceCollection services)
    {
        services.AddHttpClient<ITokenisationClient, TokenisationClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new ClosedConnectionHandler(_tokenisation.Server.CreateHandler()))
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan);
        services.AddHttpClient<ICardPlatformClient, CardPlatformClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new ClosedConnectionHandler(_cardPlatform.Server.CreateHandler()))
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// Makes the in-memory connection behave like a real one when the API gives up on a call. A real connection that
    /// the client has closed gives it no response at all, but the in-memory server answers a cancelled request with
    /// a 499 that races with the cancellation, so a timeout could surface as a response the card platform never sent.
    /// </summary>
    private sealed class ClosedConnectionHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return response;
        }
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
