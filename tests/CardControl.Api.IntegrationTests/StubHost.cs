extern alias CardPlatformStub;
extern alias TokenisationStub;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace CardControl.Api.IntegrationTests;

/// <summary>
/// Hosts the unchanged starter stubs inside the test process (design D10).
/// </summary>
/// <remarks>
/// The stubs use top-level statements, so their <c>Program</c> class is internal. The factory only needs
/// any public class from the stub's assembly to find its entry point, so <c>CardStore</c> and
/// <c>TokenVault</c> stand in. Each call returns a new instance with fresh seed data. Dispose it after use.
/// </remarks>
public static class StubHost
{
    public static WebApplicationFactory<CardPlatformStub::CardStore> CreateCardPlatform() =>
        new QuietFactory<CardPlatformStub::CardStore>();

    public static WebApplicationFactory<TokenisationStub::TokenVault> CreateTokenisation() =>
        new QuietFactory<TokenisationStub::TokenVault>();

    private sealed class QuietFactory<TEntryPoint> : WebApplicationFactory<TEntryPoint> where TEntryPoint : class
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.Quiet();
    }
}
