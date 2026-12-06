using CardControl.Api.Cards;
using CardControl.Api.Downstream;
using Microsoft.Extensions.DependencyInjection;

namespace CardControl.Api.UnitTests;

/// <summary>
/// The HTTP handler the two downstream clients use in production. The test hosts replace it with their fakes, so no
/// integration test can see how it is set up; this checks the one <see cref="CardActionSetup"/> builds.
/// </summary>
public class CardActionSetupTests
{
    [Theory]
    [Trait("AC", "DS-10")]
    [InlineData(nameof(ITokenisationClient))]
    [InlineData(nameof(ICardPlatformClient))]
    public void AddCardActions_DownstreamClient_DoesNotFollowRedirects(string client)
    {
        using var services = new ServiceCollection().AddCardActions().BuildServiceProvider();

        // A typed client registered as AddHttpClient<IFoo, Foo>() is named after its interface (D24).
        var handler = services.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(client);
        while (handler is DelegatingHandler outer)
            handler = outer.InnerHandler!;

        Assert.False(Assert.IsType<SocketsHttpHandler>(handler).AllowAutoRedirect);
    }
}
