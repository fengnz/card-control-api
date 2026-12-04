using Microsoft.Extensions.Options;

namespace CardControl.Api.Security.Jwe;

public static class JweSetup
{
    public static IServiceCollection AddJweDecryption(this IServiceCollection services)
    {
        services.AddSingleton<IValidateOptions<JweSettings>, JweSettingsValidator>();
        services.AddOptions<JweSettings>()
            .BindConfiguration(JweSettings.SectionName)
            .ValidateOnStart();

        // Settings are read through IOptions when the store is first needed, never in Program.cs, so that
        // configuration overrides (for example in tests) are always seen.
        // Registered as the interface only: the container creates the store, so it disposes it once, at shutdown.
        services.AddSingleton<IJweKeyStore>(provider => JweKeyStore.Load(
            provider.GetRequiredService<IOptions<JweSettings>>().Value,
            provider.GetRequiredService<IHostEnvironment>().ContentRootPath));
        services.AddSingleton<IJweDecryptor, JweDecryptor>();

        return services;
    }
}
