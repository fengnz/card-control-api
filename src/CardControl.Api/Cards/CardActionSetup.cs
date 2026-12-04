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
        services.AddHttpClient<ITokenisationClient, TokenisationClient>((provider, client) =>
        {
            client.BaseAddress = new Uri(provider.GetRequiredService<IOptions<TokenisationSettings>>().Value.BaseUrl);
            client.Timeout = Timeout.InfiniteTimeSpan;
        });
        services.AddHttpClient<ICardPlatformClient, CardPlatformClient>((provider, client) =>
        {
            client.BaseAddress = new Uri(provider.GetRequiredService<IOptions<CardPlatformSettings>>().Value.BaseUrl);
            client.Timeout = Timeout.InfiniteTimeSpan;
        });

        services.AddScoped<ICardActionService, CardActionService>();
        services.AddSingleton<ISecurityEvents, SecurityEvents>();
        return services;
    }
}
