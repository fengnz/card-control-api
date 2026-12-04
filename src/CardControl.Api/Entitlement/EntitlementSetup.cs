using Microsoft.Extensions.Options;

namespace CardControl.Api.Entitlement;

public static class EntitlementSetup
{
    public static IServiceCollection AddEntitlement(this IServiceCollection services)
    {
        services.AddSingleton<IValidateOptions<PartnersSettings>, PartnersSettingsValidator>();
        services.AddOptions<PartnersSettings>()
            .BindConfiguration(PartnersSettings.SectionName)
            .ValidateOnStart();

        services.AddSingleton<IEntitlementPolicy, EntitlementPolicy>();
        return services;
    }
}
