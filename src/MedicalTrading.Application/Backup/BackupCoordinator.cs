using System.Diagnostics;
using System.Text.Json;
using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Application.Identity;
using MedicalTrading.Application.Notifications;
using MedicalTrading.Contracts.Backup;
using MedicalTrading.Domain.Auditing;
using MedicalTrading.Domain.Notifications;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MedicalTrading.Application.Backup;

/// <summary>Who asked for a backup operation, and whether the request came from the Main Computer itself.</summary>
public sealed record BackupCaller(long? UserId, string? UserName, string? ClientMachine, string? ClientIp, bool IsLocal)
{
    public static BackupCaller Scheduler { get; } = new(null, "Automatic backup", Environment.MachineName, null, true);
}

/// <summary>
/// Runs backups and restores (plan 01), one at a time. "Backup Now" and "Restore" run in the background and are
/// followed by polling <see cref="GetStatus"/>; the daily backup is started by the API's scheduler.
/// Every result is written to the backup log (outside the database) and to the audit trail.
/// </summary>
public sealed class BackupCoordinator(
    IBackupEngine engine,
    IBackupStore store,
    MaintenanceState maintenance,
    IServiceScopeFactory scopes,
    TimeProvider clock,
    IOptions<BackupOptions> options,
    ILogger<BackupCoordinator> logger) : IRecentBackupCheck, IDisposable
{
    private const int LogScanSize = 500;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _state = new();
    private BackupOperationDto? _current;
    private Task _running = Task.CompletedTask;
    private BackupStopReason _folderProblem;
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    // At start-up a missed backup is run if no AUTOMATIC backup has SUCCEEDED since the last scheduled time.
    private volatile bool _catchUpRequested = true;
    // The last automatic backup attempt, also kept in memory: if the backup log cannot be written, the scheduler must still
    // know that today's backup was attempted, or it would start it again and again.
    private (DateTime AtUtc, bool Succeeded)? _lastAutomatic;

    /// <summary>Completes when the settings change, so the scheduler re-plans immediately.</summary>
    public Task SettingsChanged => Volatile.Read(ref _changed).Task;

    // ---------------------------------------------------------------- queries

    public BackupStatusDto GetStatus(BackupCaller caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        var settings = store.LoadSettings();
        var reason = CurrentStopReason(settings);
        var backups = store.ReadLog(LogScanSize).Where(e => e.Type is BackupLogType.Automatic or BackupLogType.Manual).ToList();
        var last = backups.FirstOrDefault();
        var lastOk = backups.FirstOrDefault(e => e.Succeeded);
        var now = UtcNow;
        var needsAttention = reason != BackupStopReason.None
            || last is { Succeeded: false }
            || lastOk is null
            || now - lastOk.AtUtc > TimeSpan.FromHours(options.Value.AttentionAfterHours);

        BackupOperationDto? current;
        lock (_state) current = _current;

        return new BackupStatusDto(
            settings.Folder,
            settings.DailyTime,
            settings.KeepDays,
            reason == BackupStopReason.None,
            reason,
            reason == BackupStopReason.None ? NextRunUtc(now) : null,
            last,
            lastOk,
            current,
            needsAttention,
            caller.IsLocal,
            Environment.MachineName);
    }

    /// <summary>A backup (automatic or Backup Now) succeeded within <paramref name="within"/>: data deleted after it can be restored.</summary>
    public bool HasRecentSuccessfulBackup(TimeSpan within) =>
        store.ReadLog(LogScanSize).Any(e => e.Succeeded && e.Type is BackupLogType.Automatic or BackupLogType.Manual && UtcNow - e.AtUtc <= within);

    public IReadOnlyList<BackupLogEntryDto> GetLog(int max) => store.ReadLog(Math.Clamp(max, 1, LogScanSize));

    /// <summary>The backups in the backup folder that can be restored, newest first.</summary>
    public IReadOnlyList<BackupFileDto> ListFiles()
    {
        var folder = store.LoadSettings().Folder;
        if (folder is null || !Directory.Exists(folder))
            return [];
        return [.. new DirectoryInfo(folder).EnumerateFiles("*" + BackupFileNames.Extension, SearchOption.TopDirectoryOnly)
            .Select(f => (file: f, ok: BackupFileNames.TryParse(f.Name, out _, out var safety), safety))
            .Where(f => f.ok)
            .OrderByDescending(f => f.file.LastWriteTimeUtc)
            .Select(f => new BackupFileDto(f.file.Name, f.file.FullName, f.file.LastWriteTimeUtc, f.file.Length, f.safety))];
    }

    // ---------------------------------------------------------------- settings

    public async Task<BackupStatusDto> UpdateSettingsAsync(UpdateBackupSettingsRequest request, BackupCaller caller,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireLocal(caller);

        var folder = request.Folder?.Trim().TrimEnd('\\', '/');
        if (string.IsNullOrEmpty(folder) || !Path.IsPathFullyQualified(folder + Path.DirectorySeparatorChar))
            throw new ValidationException(nameof(request.Folder), "Choose a folder on the Main Computer (a full path such as D:\\Backups).");
        if (request.KeepDays is < BackupSettings.MinKeepDays or > BackupSettings.MaxKeepDays)
            throw new ValidationException(nameof(request.KeepDays),
                $"Keep backups for {BackupSettings.MinKeepDays} to {BackupSettings.MaxKeepDays} days.");
        var problem = CheckFolder(folder);
        if (problem != BackupStopReason.None)
            throw new ValidationException(nameof(request.Folder), StopReasonMessage(problem, folder));

        var old = store.LoadSettings();
        var updated = new BackupSettings(folder, new TimeOnly(request.DailyTime.Hour, request.DailyTime.Minute), request.KeepDays);
        if (updated != old)
        {
            store.SaveSettings(updated);
            var now = UtcNow;
            if (!string.Equals(old.Folder, updated.Folder, StringComparison.OrdinalIgnoreCase))
                await RecordAsync(Setting(now, caller, "Folder", old.Folder, updated.Folder), caller, cancellationToken);
            if (old.DailyTime != updated.DailyTime)
                await RecordAsync(Setting(now, caller, "DailyTime", old.DailyTime.ToString("HH:mm", null), updated.DailyTime.ToString("HH:mm", null)),
                    caller, cancellationToken);
            if (old.KeepDays != updated.KeepDays)
                await RecordAsync(Setting(now, caller, "KeepDays", old.KeepDays.ToString(null, null), updated.KeepDays.ToString(null, null)),
                    caller, cancellationToken);
        }

        // A valid folder was just saved: restart the automation and run a missed backup if needed (plan 01 §5).
        _folderProblem = BackupStopReason.None;
        _catchUpRequested = true;
        Signal();
        return GetStatus(caller);
    }

    // ---------------------------------------------------------------- operations

    /// <summary>"Backup Now": starts in the background; follow it with <see cref="GetStatus"/>.</summary>
    public BackupOperationDto StartManualBackup(BackupCaller caller)
    {
        RequireLocal(caller);
        return Start(BackupOperationKind.Backup, caller.UserName,
            op => RunBackupAsync(BackupLogType.Manual, op, caller, reportStages: true, CancellationToken.None));
    }

    /// <summary>Starts a restore in the background (plan 01 §7).</summary>
    public BackupOperationDto StartRestore(RestoreBackupRequest request, BackupCaller caller)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireLocal(caller);
        if (!RestoreConfirmation.Matches(request.Confirmation))
            throw new ValidationException(nameof(request.Confirmation),
                $"Type {RestoreConfirmation.English} or {RestoreConfirmation.Arabic} to confirm the restore.");

        var path = request.FilePath?.Trim();
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path) || !File.Exists(path))
            throw new ValidationException(nameof(request.FilePath), "The backup file was not found on the Main Computer.");
        if (!path.EndsWith(BackupFileNames.Extension, StringComparison.OrdinalIgnoreCase))
            throw new ValidationException(nameof(request.FilePath), "Choose a backup file (.bak) made by this program.");

        var folder = store.LoadSettings().Folder;
        var problem = CheckFolder(folder);
        if (problem != BackupStopReason.None)
            throw new BusinessRuleException(
                "A safety backup of the current data is taken before every restore, so a working backup folder is needed. " +
                StopReasonMessage(problem, folder));

        return Start(BackupOperationKind.Restore, caller.UserName, op => RunRestoreAsync(op, path, caller));
    }

    /// <summary>The daily backup (called by the scheduler). Waits for a running operation to finish first.</summary>
    public async Task RunAutomaticAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        var op = new BackupOperationDto(Guid.NewGuid(), BackupOperationKind.Backup, BackupStage.Starting, UtcNow, BackupCaller.Scheduler.UserName);
        lock (_state) _current = op;
        try
        {
            await RunBackupAsync(BackupLogType.Automatic, op, BackupCaller.Scheduler, reportStages: true, cancellationToken);
        }
        finally
        {
            lock (_state) _current = null;
            _gate.Release();
        }
    }

    /// <summary>Completes when the operation running in the background (if any) has finished. For tests and shutdown.</summary>
    public Task WhenIdleAsync()
    {
        lock (_state) return _running;
    }

    // ---------------------------------------------------------------- schedule

    /// <summary>The next daily backup time, or null when no folder has been chosen.</summary>
    public DateTime? NextRunUtc(DateTime nowUtc)
    {
        var settings = store.LoadSettings();
        if (settings.Folder is null) return null;
        return BackupSchedule.ToUtc(BackupSchedule.NextOccurrence(ToLocal(nowUtc), settings.DailyTime), clock.LocalTimeZone);
    }

    /// <summary>
    /// Whether the scheduler should run the daily backup now: the last scheduled time has passed and no automatic backup
    /// was attempted since then (or, right after start-up or a settings change, none succeeded since then).
    /// Clears the catch-up request.
    /// </summary>
    public bool TakeDueRun(DateTime nowUtc)
    {
        var requireSuccess = _catchUpRequested;
        _catchUpRequested = false;

        var settings = store.LoadSettings();
        if (settings.Folder is null) return false;
        var lastScheduledUtc = BackupSchedule.ToUtc(BackupSchedule.LastOccurrence(ToLocal(nowUtc), settings.DailyTime), clock.LocalTimeZone);
        var since = store.ReadLog(LogScanSize).Where(e => e.Type == BackupLogType.Automatic && e.AtUtc >= lastScheduledUtc)
            .Select(e => e.Succeeded).ToList();
        if (_lastAutomatic is { } last && last.AtUtc >= lastScheduledUtc)
            since.Add(last.Succeeded);
        return requireSuccess ? !since.Any(ok => ok) : since.Count == 0;
    }

    // ---------------------------------------------------------------- internals

    private BackupOperationDto Start(BackupOperationKind kind, string? startedBy, Func<BackupOperationDto, Task> body)
    {
        if (!_gate.Wait(0))
            throw new BusinessRuleException("A backup or restore is already running. Wait for it to finish.");

        var op = new BackupOperationDto(Guid.NewGuid(), kind, BackupStage.Starting, UtcNow, startedBy);
        lock (_state)
        {
            _current = op;
            _running = Task.Run(async () =>
            {
                try
                {
                    await body(op);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Backup operation {Kind} failed unexpectedly", kind);
                }
                finally
                {
                    lock (_state) _current = null;
                    _gate.Release();
                }
            });
        }
        return op;
    }

    private void SetStage(BackupOperationDto op, BackupStage stage)
    {
        lock (_state)
        {
            if (_current?.Id == op.Id)
                _current = _current with { Stage = stage };
        }
    }

    /// <returns>The log entry, and the backup file when it succeeded.</returns>
    private async Task<(BackupLogEntryDto Entry, string? File)> RunBackupAsync(
        BackupLogType type, BackupOperationDto op, BackupCaller caller, bool reportStages, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        var settings = store.LoadSettings();
        if (reportStages) SetStage(op, BackupStage.CheckingFolder);

        var problem = CheckFolder(settings.Folder);
        if (problem != BackupStopReason.None)
        {
            // No backup anywhere else and nothing deleted: the automation stops until a valid folder is saved.
            _folderProblem = problem;
            var stopped = Entry(type, caller, op, false, null, null, watch, StopReasonMessage(problem, settings.Folder));
            await RecordAsync(stopped, caller, cancellationToken);
            return (stopped, null);
        }

        var folder = settings.Folder!;
        var nowLocal = ToLocal(UtcNow);
        var fileName = BackupFileNames.For(nowLocal, safety: type == BackupLogType.SafetyBeforeRestore);
        var final = Path.Combine(folder, fileName);
        var temp = Path.ChangeExtension(final, BackupFileNames.TempExtension);
        BackupLogEntryDto entry;
        try
        {
            TryDelete(temp);
            if (reportStages) SetStage(op, BackupStage.Dumping);
            await engine.DumpAsync(temp, cancellationToken);
            if (reportStages) SetStage(op, BackupStage.Verifying);
            await engine.VerifyAsync(temp, cancellationToken);

            File.Move(temp, final, overwrite: true);
            _folderProblem = BackupStopReason.None;
            var size = new FileInfo(final).Length;

            if (type != BackupLogType.SafetyBeforeRestore)
            {
                if (reportStages) SetStage(op, BackupStage.CleaningUp);
                DeleteOldBackups(folder, fileName, settings.KeepDays, DateOnly.FromDateTime(nowLocal));
            }
            entry = Entry(type, caller, op, true, fileName, size, watch, null);
        }
        catch (Exception ex)
        {
            // The previous backup is kept; only the incomplete new file is removed.
            TryDelete(temp);
            logger.LogError(ex, "{Type} backup failed", type);
            entry = Entry(type, caller, op, false, fileName, null, watch, Describe(ex));
            await RecordAsync(entry, caller, CancellationToken.None);
            if (ex is OperationCanceledException) throw;
            return (entry, null);
        }

        await RecordAsync(entry, caller, cancellationToken);
        return (entry, final);
    }

    private async Task RunRestoreAsync(BackupOperationDto op, string path, BackupCaller caller)
    {
        var watch = Stopwatch.StartNew();
        var fileName = Path.GetFileName(path);
        var ct = CancellationToken.None; // a restore is never abandoned half-way

        SetStage(op, BackupStage.Verifying);
        try
        {
            await engine.VerifyAsync(path, ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Restore refused: {File} is not a valid backup", fileName);
            await RecordAsync(Entry(BackupLogType.Restore, caller, op, false, fileName, null, watch,
                "The backup file is not valid, so nothing was changed. " + Describe(ex)), caller, ct);
            return;
        }

        maintenance.Enter();
        logger.LogWarning("Maintenance mode: restoring {File} (requested by {User})", fileName, caller.UserName);

        SetStage(op, BackupStage.SafetyBackup);
        var (safety, safetyFile) = await RunBackupAsync(BackupLogType.SafetyBeforeRestore, op, caller, reportStages: false, ct);
        if (safetyFile is null)
        {
            maintenance.Exit();
            await RecordAsync(Entry(BackupLogType.Restore, caller, op, false, fileName, null, watch,
                "The safety backup of the current data failed, so nothing was changed. " + safety.Error), caller, ct);
            return;
        }

        SetStage(op, BackupStage.Restoring);
        try
        {
            await engine.RestoreAsync(path, ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Restore of {File} failed; returning to the safety backup {Safety}", fileName, safety.FileName);
            try
            {
                await engine.RestoreAsync(safetyFile, ct);
                InvalidateCaches();
                maintenance.Exit();
                await RecordAsync(Entry(BackupLogType.Restore, caller, op, false, fileName, null, watch,
                    $"The restore failed: {Describe(ex)} The data was returned to its state before the restore ({safety.FileName})."), caller, ct);
            }
            catch (Exception rollbackEx)
            {
                logger.LogCritical(rollbackEx, "Returning to the safety backup {Safety} FAILED. The database may be incomplete.", safetyFile);
                maintenance.Enter("The system is stopped for maintenance: a database restore failed. Contact the administrator.");
                await RecordAsync(Entry(BackupLogType.Restore, caller, op, false, fileName, null, watch,
                    $"The restore failed and the data could not be returned automatically. Restore the safety backup {safetyFile} " +
                    "(Backup tab, or deploy\\backup\\restore-database.ps1). The system stays in maintenance mode until then. " +
                    $"Error: {Describe(ex)}"), caller, ct);
            }
            return;
        }

        // Done: cached permissions belong to the old data, and every session is ended (everyone signs in again).
        InvalidateCaches();
        maintenance.EndAllSessions(UtcNow);
        maintenance.Exit();
        logger.LogWarning("Restore of {File} completed; all sessions ended", fileName);
        await RecordAsync(Entry(BackupLogType.Restore, caller, op, true, fileName, new FileInfo(path).Length, watch, null), caller, ct);
    }

    private void DeleteOldBackups(string folder, string newest, int keepDays, DateOnly today)
    {
        var names = Directory.EnumerateFiles(folder, "*" + BackupFileNames.Extension, SearchOption.TopDirectoryOnly).Select(Path.GetFileName).OfType<string>();
        foreach (var name in BackupFileNames.SelectForDeletion(names, newest, today, keepDays))
        {
            try
            {
                File.Delete(Path.Combine(folder, name));
                logger.LogInformation("Deleted old backup {File}", name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Could not delete old backup {File}", name);
            }
        }
    }

    private BackupStopReason CurrentStopReason(BackupSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Folder)) return BackupStopReason.NoFolder;
        if (!Directory.Exists(settings.Folder)) return BackupStopReason.FolderNotFound;
        return _folderProblem == BackupStopReason.FolderNotWritable ? BackupStopReason.FolderNotWritable : BackupStopReason.None;
    }

    /// <summary>The folder exists and the backup service can create and delete files in it.</summary>
    internal static BackupStopReason CheckFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return BackupStopReason.NoFolder;
        if (!Directory.Exists(folder)) return BackupStopReason.FolderNotFound;
        try
        {
            var probe = Path.Combine(folder, $".write-test-{Guid.NewGuid():N}.tmp");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return BackupStopReason.None;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return BackupStopReason.FolderNotWritable;
        }
    }

    internal static string StopReasonMessage(BackupStopReason reason, string? folder) => reason switch
    {
        BackupStopReason.NoFolder => "No backup folder has been chosen.",
        BackupStopReason.FolderNotFound => $"Backup folder not found: {folder}",
        BackupStopReason.FolderNotWritable => $"The backup folder cannot be written to: {folder}",
        _ => "",
    };

    private static string Describe(Exception ex) => ex switch
    {
        BackupException => ex.Message,
        OperationCanceledException => "Cancelled because the server is stopping.",
        IOException or UnauthorizedAccessException => "The backup file could not be written or read: " + ex.Message,
        _ => "Unexpected error: " + ex.Message,
    };

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best effort */ }
    }

    private static void RequireLocal(BackupCaller caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (!caller.IsLocal)
            throw new ForbiddenException("Backup settings, Backup Now and Restore can be used only on the Main Computer.");
    }

    private void Signal() => Interlocked.Exchange(ref _changed, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

    private void InvalidateCaches()
    {
        using var scope = scopes.CreateScope();
        scope.ServiceProvider.GetService<IUserAccessService>()?.InvalidateAll();
    }

    private BackupLogEntryDto Entry(BackupLogType type, BackupCaller caller, BackupOperationDto op, bool ok, string? fileName,
        long? size, Stopwatch watch, string? error) =>
        new(UtcNow, type, ok, fileName, size, Math.Round(watch.Elapsed.TotalSeconds, 1), caller.UserName, caller.ClientMachine, error,
            OperationId: op.Id);

    private static BackupLogEntryDto Setting(DateTime now, BackupCaller caller, string setting, string? oldValue, string? newValue) =>
        new(now, BackupLogType.SettingsChanged, true, null, null, null, caller.UserName, caller.ClientMachine, null, setting, oldValue, newValue);

    /// <summary>Backup log first (survives restores), then the audit trail (searchable with everything else).</summary>
    private async Task RecordAsync(BackupLogEntryDto entry, BackupCaller caller, CancellationToken cancellationToken)
    {
        if (entry.Type == BackupLogType.Automatic)
            _lastAutomatic = (entry.AtUtc, entry.Succeeded);

        string? logProblem = null;
        try
        {
            store.AppendLog(entry);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "Could not write the backup log");
            logProblem = "The backup log cannot be written (" + ex.Message + "). Check the permissions of the backup data folder.";
        }

        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
            db.AuditLogs.Add(new AuditLog
            {
                TimestampUtc = entry.AtUtc,
                UserId = caller.UserId,
                UserName = Truncate(caller.UserName, 100),
                Action = AuditAction.SensitiveOperation,
                EntityType = "Backup." + entry.Type,
                EntityId = Truncate(entry.FileName ?? entry.Setting, 64),
                Changes = JsonSerializer.Serialize(entry),
                ClientMachine = Truncate(caller.ClientMachine, 100),
                ClientIp = Truncate(caller.ClientIp, 64),
            });

            // Plan 07 §2: a failed / stopped backup alerts administrators (once a day); the next success closes it.
            if (entry.Type is BackupLogType.Automatic or BackupLogType.Manual
                && scope.ServiceProvider.GetService<INotificationSink>() is { } notifications)
            {
                if (logProblem is not null)
                {
                    var key = $"BackupLog:{ToLocal(entry.AtUtc):yyyy-MM-dd}";
                    if (!await notifications.ExistsAsync(key, cancellationToken))
                        notifications.NotifyPermission(NotificationType.BackupProblem, NotificationSeverity.Critical,
                            Contracts.Security.Permissions.Administration.Backup,
                            new Dictionary<string, string> { ["error"] = logProblem, ["file"] = entry.FileName ?? "" }, dedupKey: key);
                }
                else if (entry.Succeeded)
                {
                    await notifications.CloseTypeAsync(NotificationType.BackupProblem, null, cancellationToken);
                }
                else
                {
                    var key = $"BackupProblem:{ToLocal(entry.AtUtc):yyyy-MM-dd}";
                    if (!await notifications.ExistsAsync(key, cancellationToken))
                        notifications.NotifyPermission(NotificationType.BackupProblem, NotificationSeverity.Critical,
                            Contracts.Security.Permissions.Administration.Backup,
                            new Dictionary<string, string> { ["error"] = entry.Error ?? "", ["file"] = entry.FileName ?? "" },
                            dedupKey: key);
                }
            }
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The database may be unavailable (that can be why a backup failed): the backup log still has the entry.
            logger.LogWarning(ex, "Could not write the backup event to the audit trail");
        }
    }

    public void Dispose() => _gate.Dispose();

    private static string? Truncate(string? value, int max) => value is null || value.Length <= max ? value : value[..max];

    private DateTime UtcNow => clock.GetUtcNow().UtcDateTime;

    private DateTime ToLocal(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(utc, clock.LocalTimeZone);
}
