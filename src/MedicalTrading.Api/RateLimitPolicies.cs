using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace MedicalTrading.Api;

internal static class RateLimitPolicies
{
    public const string Login = "login";

    /// <summary>Slows down password guessing: at most 10 sign-in attempts per minute per computer.</summary>
    public static IServiceCollection AddApiRateLimiting(this IServiceCollection services) =>
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(Login, http => RateLimitPartition.GetFixedWindowLimiter(
                http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
        });
}
