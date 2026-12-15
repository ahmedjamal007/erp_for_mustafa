using System.Globalization;
using MedicalTrading.ApiClient.Http;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.Backup;

namespace MedicalTrading.ApiClient.Endpoints;

/// <summary>Database backup and restore (administrators). Changes are accepted only from the Main Computer.</summary>
public sealed class BackupApi(ApiConnection api)
{
    public Task<BackupStatusDto> GetStatusAsync(CancellationToken ct = default) =>
        api.GetAsync<BackupStatusDto>(ApiRoutes.Backup.Status, ct);

    public Task<IReadOnlyList<BackupLogEntryDto>> GetLogAsync(int count = 50, CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<BackupLogEntryDto>>(ApiRoutes.Backup.Log + "?count=" + count.ToString(CultureInfo.InvariantCulture), ct);

    public Task<IReadOnlyList<BackupFileDto>> GetFilesAsync(CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<BackupFileDto>>(ApiRoutes.Backup.Files, ct);

    public Task<BackupStatusDto> UpdateSettingsAsync(UpdateBackupSettingsRequest request, CancellationToken ct = default) =>
        api.PutAsync<UpdateBackupSettingsRequest, BackupStatusDto>(ApiRoutes.Backup.Settings, request, ct);

    /// <summary>Starts "Backup Now"; follow it with <see cref="GetStatusAsync"/>.</summary>
    public Task<BackupOperationDto> RunNowAsync(CancellationToken ct = default) =>
        api.PostAsync<object, BackupOperationDto>(ApiRoutes.Backup.Run, new { }, ct);

    /// <summary>Starts a restore; follow it with <see cref="GetStatusAsync"/>. When it succeeds every session ends.</summary>
    public Task<BackupOperationDto> RestoreAsync(string filePath, string confirmation, CancellationToken ct = default) =>
        api.PostAsync<RestoreBackupRequest, BackupOperationDto>(ApiRoutes.Backup.Restore, new RestoreBackupRequest(filePath, confirmation), ct);
}
