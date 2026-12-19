namespace MedicalTrading.Contracts.Backup;

public enum BackupLogType
{
    /// <summary>The daily scheduled backup (or a missed one run late).</summary>
    Automatic = 1,
    /// <summary>"Backup Now".</summary>
    Manual = 2,
    /// <summary>Copy of the database taken just before a restore (BeforeRestore_*.bak, never deleted automatically).</summary>
    SafetyBeforeRestore = 3,
    Restore = 4,
    SettingsChanged = 5,
}

/// <summary>Why the automatic backup is stopped (plan 01 §5).</summary>
public enum BackupStopReason
{
    None = 0,
    NoFolder = 1,
    FolderNotFound = 2,
    FolderNotWritable = 3,
}

public enum BackupOperationKind
{
    Backup = 1,
    Restore = 2,
}

/// <summary>Progress of the running operation, for display.</summary>
public enum BackupStage
{
    Starting = 0,
    CheckingFolder = 1,
    Dumping = 2,
    Verifying = 3,
    SafetyBackup = 4,
    Restoring = 5,
    CleaningUp = 6,
}

/// <summary>One line of the backup log. Kept outside the database so it survives a restore.</summary>
public record BackupLogEntryDto(
    DateTime AtUtc,
    BackupLogType Type,
    bool Succeeded,
    string? FileName,
    long? SizeBytes,
    double? DurationSeconds,
    string? UserName,
    string? ClientMachine,
    string? Error,
    string? Setting = null,
    string? OldValue = null,
    string? NewValue = null,
    /// <summary>The operation this entry ends (matches <see cref="BackupOperationDto.Id"/>).</summary>
    Guid? OperationId = null);

/// <summary>A backup or restore that is running now (started by "Backup Now", "Restore" or the schedule).</summary>
public record BackupOperationDto(Guid Id, BackupOperationKind Kind, BackupStage Stage, DateTime StartedAtUtc, string? StartedBy);

public record BackupStatusDto(
    string? Folder,
    TimeOnly DailyTime,
    int KeepDays,
    /// <summary>False when the automatic backup is stopped: see <see cref="StopReason"/>.</summary>
    bool IsAutomationRunning,
    BackupStopReason StopReason,
    DateTime? NextRunUtc,
    BackupLogEntryDto? LastBackup,
    BackupLogEntryDto? LastSuccessfulBackup,
    BackupOperationDto? CurrentOperation,
    /// <summary>Stopped, last backup failed, or no successful backup for more than a day.</summary>
    bool NeedsAttention,
    /// <summary>Settings, Backup Now and Restore are allowed only from the Main Computer itself.</summary>
    bool CanManageFromThisComputer,
    string ServerMachineName);

/// <param name="Folder">A folder on the Main Computer that already exists.</param>
/// <param name="KeepDays">Keep the backups of the last N days (1 = only the newest backup).</param>
public record UpdateBackupSettingsRequest(string Folder, TimeOnly DailyTime, int KeepDays);

public record BackupFileDto(string FileName, string FullPath, DateTime ModifiedAtUtc, long SizeBytes, bool IsSafetyBackup);

/// <param name="FilePath">Full path on the Main Computer.</param>
/// <param name="Confirmation">Must be <see cref="RestoreConfirmation.English"/> or <see cref="RestoreConfirmation.Arabic"/>.</param>
public record RestoreBackupRequest(string FilePath, string Confirmation);

/// <summary>The word the administrator types to confirm a restore (plan 01 Q5).</summary>
public static class RestoreConfirmation
{
    public const string English = "RESTORE";
    public const string Arabic = "استعادة";

    public static bool Matches(string? text)
    {
        var value = text?.Trim();
        return string.Equals(value, English, StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, Arabic, StringComparison.Ordinal);
    }
}
