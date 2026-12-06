using CardControl.Api.Downstream;
using Microsoft.Extensions.Options;

namespace CardControl.Api.Cards;

public static class CardActionSetup
{
    public static IServiceCollection AddCardActions(this IServiceCollection services)
    {
        services.AddSingleton<DownstreamSettingsValidator>();
        services.AddSingleton<IValidateOptions<TokenisationSettings>>(p => p.GetRequiredService<DownstreamSettingsValidator>());
        services.AddSingleton<IValidateOptions<CardPlatformSettings>>(p => p.GetRequiredService<DownstreamSettingsValidator>());
        services.AddSingleton<IValidateOptions<DownstreamSettings>>(p => p.GetRequiredService<DownstreamSettingsValidator>());

        services.AddOptions<TokenisationSettings>().BindConfiguration(TokenisationSettings.SectionName).ValidateOnStart();
        services.AddOptions<CardPlatformSettings>().BindConfiguration(CardPlatformSettings.SectionName).ValidateOnStart();
        services.AddOptions<DownstreamSettings>().BindConfiguration(DownstreamSettings.SectionName).ValidateOnStart();

        services.AddSingleton<IDownstreamCaller, DownstreamCaller>();

        // The base addresses are read when a client is first created, never in Program.cs, so that configuration
        // overrides (for example in tests) are always seen. HttpClient's own timeout is off (its default is 100 s):
        // DownstreamCaller times each attempt and the request as a whole.
        //
        // RemoveAllLoggers: the factory's own logging of each request writes the address and, for a failed one, the
        // whole exception with its message at Information. DownstreamCaller already logs every attempt under the rules
        // of design §5 (the exception's type only, no address), so those lines would be a second, unfiltered way for
        // text from a failure to reach the log (PAN-01, DS-09).
        //
        // No redirects: on a 307 or 308 the handler would send the same request again, body included, to whatever
        // Location names, and the tokenisation request's body is the PAN. A 3xx is an answer this API doesn't know,
        // so DownstreamCaller makes it a 502 like any other (DS-10, D31). The test hosts replace this handler with
        // their fakes, so CardActionSetupTests checks the one built here.
        services.AddHttpClient<ITokenisationClient, TokenisationClient>((provider, client) =>
            {
                client.BaseAddress = new Uri(provider.GetRequiredService<IOptions<TokenisationSettings>>().Value.BaseUrl);
                client.Timeout = Timeout.InfiniteTimeSpan;
            })
            .UseSocketsHttpHandler((handler, _) => handler.AllowAutoRedirect = false)
            .RemoveAllLoggers();
        services.AddHttpClient<ICardPlatformClient, CardPlatformClient>((provider, client) =>
            {
                client.BaseAddress = new Uri(provider.GetRequiredService<IOptions<CardPlatformSettings>>().Value.BaseUrl);
                client.Timeout = Timeout.InfiniteTimeSpan;
            })
            .UseSocketsHttpHandler((handler, _) => handler.AllowAutoRedirect = false)
            .RemoveAllLoggers();

        services.AddScoped<ICardActionService, CardActionService>();
        services.AddSingleton<ISecurityEvents, SecurityEvents>();
        return services;
    }
}
