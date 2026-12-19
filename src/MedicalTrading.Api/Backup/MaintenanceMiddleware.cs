using MedicalTrading.Application.Backup;
using MedicalTrading.Contracts;
using Microsoft.AspNetCore.Mvc;

namespace MedicalTrading.Api.Backup;

/// <summary>
/// While a restore runs (plan 01 §7), every request gets 503 "under maintenance", except the health check,
/// the anonymous server info (clients show the state) and the backup endpoints called from the Main Computer
/// (the administrator follows the restore, or repairs a failed one).
/// </summary>
internal sealed class MaintenanceMiddleware(RequestDelegate next, IMaintenanceState maintenance)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!maintenance.IsActive || IsAllowed(context))
        {
            await next(context);
            return;
        }

        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status503ServiceUnavailable,
            Title = "Under maintenance",
            Detail = maintenance.Message ?? MaintenanceState.DefaultMessage,
        };
        context.Response.StatusCode = problem.Status.Value;
        context.Response.Headers.RetryAfter = "60";
        await context.Response.WriteAsJsonAsync(problem, options: null, contentType: "application/problem+json");
    }

    private static bool IsAllowed(HttpContext context)
    {
        var path = context.Request.Path.Value?.TrimStart('/') ?? "";
        return path.Equals(ApiRoutes.Health, StringComparison.OrdinalIgnoreCase)
            || path.Equals(ApiRoutes.Server.Info, StringComparison.OrdinalIgnoreCase)
            || (path.StartsWith(ApiRoutes.Backup.Prefix, StringComparison.OrdinalIgnoreCase) && RequestOrigin.IsLocal(context));
    }
}
