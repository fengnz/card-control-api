using CardControl.Api.Errors;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace CardControl.Api.Security;

public static class AuthenticationSetup
{
    /// <summary>
    /// JWT bearer authentication against the identity provider, and a fallback authorization policy that
    /// protects every endpoint unless it is explicitly marked <c>AllowAnonymous</c> (design §4.1).
    /// </summary>
    public static IServiceCollection AddPartnerAuthentication(this IServiceCollection services, IHostEnvironment environment)
    {
        services.AddSingleton<IValidateOptions<AuthenticationSettings>, AuthenticationSettingsValidator>();
        services.AddOptions<AuthenticationSettings>()
            .BindConfiguration(AuthenticationSettings.SectionName)
            .ValidateOnStart();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<AuthenticationSettings>>((options, settings) =>
                ConfigureJwtBearer(options, settings.Value, environment));

        // The fallback policy applies to every endpoint that has no authorization metadata of its own.
        services.AddAuthorizationBuilder().SetFallbackPolicy(
            new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .RequireRole(PartnerClaims.WriteRole)
                .RequireAssertion(context =>
                    !string.IsNullOrWhiteSpace(context.User.FindFirst(PartnerClaims.AuthorizedParty)?.Value))
                .Build());

        return services;
    }

    private static void ConfigureJwtBearer(JwtBearerOptions options, AuthenticationSettings settings, IHostEnvironment environment)
    {
        options.Authority = settings.Authority;

        // The mock identity provider uses plain HTTP, so metadata over HTTP is allowed in Development only.
        options.RequireHttpsMetadata = !environment.IsDevelopment();

        // Keep claim names exactly as the identity provider issues them ("roles", "azp").
        options.MapInboundClaims = false;

        options.TokenValidationParameters = new TokenValidationParameters
        {
            // The issuer and the signing keys come from the identity provider's discovery document.
            ValidateIssuer = true,
            ValidateIssuerSigningKey = true,
            RequireSignedTokens = true,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],

            ValidateAudience = true,
            ValidAudience = settings.Audience,

            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = settings.ClockSkew,

            RoleClaimType = PartnerClaims.Roles,
        };

        options.Events = new JwtBearerEvents
        {
            // Missing, invalid, expired or wrong-audience token. The reason is deliberately not returned.
            OnChallenge = context =>
            {
                context.HandleResponse();
                context.Response.Headers.WWWAuthenticate =
                    context.AuthenticateFailure is null ? "Bearer" : "Bearer error=\"invalid_token\"";

                return ProblemResults
                    .Create(context.HttpContext, StatusCodes.Status401Unauthorized, ErrorCodes.Unauthorized, "Unauthorized")
                    .ExecuteAsync(context.HttpContext);
            },

            // A valid token that lacks the role, or does not say which partner it belongs to.
            OnForbidden = context => ProblemResults
                .Create(context.HttpContext, StatusCodes.Status403Forbidden, ErrorCodes.Forbidden, "Forbidden")
                .ExecuteAsync(context.HttpContext),
        };
    }
}
