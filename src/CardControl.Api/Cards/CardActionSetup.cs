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

        services.AddOptions<TokenisationSettings>().BindConfiguration(TokenisationSettings.SectionName).ValidateOnStart();
        services.AddOptions<CardPlatformSettings>().BindConfiguration(CardPlatformSettings.SectionName).ValidateOnStart();

        // The base addresses are read when a client is first created, never in Program.cs, so that configuration
        // overrides (for example in tests) are always seen.
        services.AddHttpClient<TokenisationClient>((provider, client) =>
            client.BaseAddress = new Uri(provider.GetRequiredService<IOptions<TokenisationSettings>>().Value.BaseUrl));
        services.AddHttpClient<CardPlatformClient>((provider, client) =>
            client.BaseAddress = new Uri(provider.GetRequiredService<IOptions<CardPlatformSettings>>().Value.BaseUrl));

        services.AddScoped<CardActionService>();
        services.AddSingleton<SecurityEvents>();
        return services;
    }
}
