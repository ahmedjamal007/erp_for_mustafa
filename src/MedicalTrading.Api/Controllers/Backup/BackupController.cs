using MedicalTrading.Api.Backup;
using MedicalTrading.Api.Security;
using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Backup;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.Backup;
using MedicalTrading.Contracts.Security;
using Microsoft.AspNetCore.Mvc;

namespace MedicalTrading.Api.Controllers.Backup;

/// <summary>
/// Database backup and restore (plan 01), administrators only. Viewing works from any computer;
/// settings, Backup Now and Restore are accepted only from the Main Computer.
/// </summary>
[HasPermission(Permissions.Administration.Backup)]
public sealed class BackupController(BackupCoordinator backups, ICurrentUser user) : ApiControllerBase
{
    private BackupCaller Caller => new(user.UserId, user.UserName, user.ClientMachine, user.ClientIp, RequestOrigin.IsLocal(HttpContext));

    [HttpGet(ApiRoutes.Backup.Status)]
    public BackupStatusDto Status() => backups.GetStatus(Caller);

    [HttpGet(ApiRoutes.Backup.Log)]
    public IReadOnlyList<BackupLogEntryDto> Log([FromQuery] int count = 50) => backups.GetLog(count);

    [HttpGet(ApiRoutes.Backup.Files)]
    public IReadOnlyList<BackupFileDto> Files() => backups.ListFiles();

    [HttpPut(ApiRoutes.Backup.Settings)]
    public Task<BackupStatusDto> UpdateSettings(UpdateBackupSettingsRequest request, CancellationToken cancellationToken) =>
        backups.UpdateSettingsAsync(request, Caller, cancellationToken);

    /// <summary>"Backup Now": returns at once; follow the progress with <see cref="Status"/>.</summary>
    [HttpPost(ApiRoutes.Backup.Run)]
    public BackupOperationDto Run() => backups.StartManualBackup(Caller);

    /// <summary>Starts a restore: returns at once; follow the progress with <see cref="Status"/>.</summary>
    [HttpPost(ApiRoutes.Backup.Restore)]
    public BackupOperationDto Restore(RestoreBackupRequest request) => backups.StartRestore(request, Caller);
}
