using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Backup;
using MedicalTrading.Application.Identity;
using MedicalTrading.Contracts.Security;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;

namespace MedicalTrading.Api.Security;

internal static class SecurityServiceCollectionExtensions
{
    public static IServiceCollection AddApiSecurity(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();
        services.Configure<SecurityOptions>(configuration.GetSection(SecurityOptions.SectionName));

        var jwt = configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();
        if (string.IsNullOrWhiteSpace(jwt.SigningKey) || jwt.SigningKey.Length < 32)
            throw new InvalidOperationException(
                "Jwt:SigningKey is missing or shorter than 32 characters. " +
                "Development: run deploy/mysql/setup-database.ps1. Production: run deploy/main-computer/install-api.ps1.");

        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.MapInboundClaims = false; // keep short claim names ("sub", "name")
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = jwt.Issuer,
                    ValidAudience = jwt.Audience,
                    IssuerSigningKey = JwtTokenService.CreateKey(jwt.SigningKey),
                    ValidateIssuerSigningKey = true,
                    ClockSkew = TimeSpan.FromMinutes(1),
                    NameClaimType = AppClaimTypes.UserName,
                };
                options.Events = new JwtBearerEvents
                {
                    // WebSockets cannot send an Authorization header: the SignalR client passes the token in the query string.
                    OnMessageReceived = context =>
                    {
                        var token = context.Request.Query["access_token"];
                        if (!string.IsNullOrEmpty(token)
                            && context.HttpContext.Request.Path.StartsWithSegments("/" + MedicalTrading.Contracts.ApiRoutes.Notifications.Hub))
                            context.Token = token;
                        return Task.CompletedTask;
                    },
                    // Reject tokens of users who were deactivated, deleted, or changed password.
                    OnTokenValidated = async context =>
                    {
                        var userId = context.Principal?.GetUserId();
                        var stamp = context.Principal?.FindFirst(AppClaimTypes.SecurityStamp)?.Value;
                        var access = userId is null
                            ? null
                            : await context.HttpContext.RequestServices.GetRequiredService<IUserAccessService>()
                                .GetAsync(userId.Value, context.HttpContext.RequestAborted);
                        if (access is null || !access.IsActive || access.SecurityStamp != stamp)
                        {
                            context.Fail("The session is no longer valid. Please sign in again.");
                            return;
                        }

                        // After a database restore every earlier session ends: the data is from another point in time.
                        var epoch = context.HttpContext.RequestServices.GetRequiredService<IMaintenanceState>().SessionEpochUtc;
                        var issuedAt = long.TryParse(context.Principal?.FindFirst("iat")?.Value, out var iat)
                            ? DateTimeOffset.FromUnixTimeSeconds(iat).UtcDateTime
                            : DateTime.MinValue;
                        if (epoch is not null && issuedAt < epoch.Value.AddSeconds(-1))
                            context.Fail("The database was restored. Please sign in again.");
                    },
                };
            });

        services.AddAuthorizationBuilder()
            // Secure by default: every endpoint requires a signed-in user unless marked [AllowAnonymous].
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

        services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, HttpCurrentUser>();
        services.AddSingleton<ITokenService, JwtTokenService>();

        _ = Permissions.All; // fail fast if the permission catalog is malformed
        return services;
    }
}
