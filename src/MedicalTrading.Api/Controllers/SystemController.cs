using System.Reflection;
using MedicalTrading.Application.Backup;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.SystemInfo;
using MedicalTrading.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace MedicalTrading.Api.Controllers;

public sealed class SystemController(AppDbContext db, TimeProvider clock, IMaintenanceState maintenance) : ApiControllerBase
{
    /// <summary>Anonymous "test connection" used by clients before sign-in.</summary>
    [AllowAnonymous]
    [HttpGet(ApiRoutes.Server.Info)]
    public async Task<ServerInfoDto> Info(CancellationToken cancellationToken)
    {
        bool databaseOnline;
        try { databaseOnline = !maintenance.IsActive && await db.Database.CanConnectAsync(cancellationToken); }
        catch (Exception) { databaseOnline = false; }

        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
        return new ServerInfoDto("Medical Trading API", version, clock.GetUtcNow().UtcDateTime, databaseOnline, maintenance.IsActive);
    }
}
