using MedicalTrading.Contracts.Backup;

namespace MedicalTrading.Application.Backup;

/// <summary>Bound from the "Backup" configuration section.</summary>
public sealed class BackupOptions
{
    public const string SectionName = "Backup";

    /// <summary>
    /// Where the backup settings and the backup log are kept: outside the database, so a restore
    /// never brings back an old folder or an old history (plan 01 §6).
    /// </summary>
    public string DataDirectory { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MedicalTrading", "backup");

    /// <summary>Folder containing mysqldump.exe and mysql.exe. Empty: the newest "MySQL Server x.y\bin" under Program Files.</summary>
    public string? MySqlBinDirectory { get; set; }

    /// <summary>Warn administrators when there has been no successful backup for longer than this.</summary>
    public int AttentionAfterHours { get; set; } = 24;
}

/// <summary>The administrator's choices (stored in backup-settings.json).</summary>
public sealed record BackupSettings(string? Folder, TimeOnly DailyTime, int KeepDays)
{
    public const int MinKeepDays = 1;
    public const int MaxKeepDays = 365;

    public static BackupSettings Default { get; } = new(null, new TimeOnly(20, 0), 1);
}

/// <summary>A failure with a message that can be shown to the administrator as is.</summary>
public sealed class BackupException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Creates, verifies and restores backup files (MySQL tools). Implemented in Infrastructure.</summary>
public interface IBackupEngine
{
    /// <summary>Writes a compressed, consistent dump of the database to <paramref name="targetFile"/> (which must not exist).</summary>
    Task DumpAsync(string targetFile, CancellationToken cancellationToken);

    /// <summary>
    /// Proves the file restores (plan 01 §4): file checks, then a test restore into a scratch database with a
    /// row count per table, then the scratch database is dropped. Throws <see cref="BackupException"/> if invalid.
    /// </summary>
    Task VerifyAsync(string file, CancellationToken cancellationToken);

    /// <summary>Replaces every table of the database with the file's content, then applies pending migrations.</summary>
    Task RestoreAsync(string file, CancellationToken cancellationToken);
}

/// <summary>Whether a recent backup exists (destructive operations require one so their effect can be undone).</summary>
public interface IRecentBackupCheck
{
    bool HasRecentSuccessfulBackup(TimeSpan within);
}

/// <summary>Backup settings, log and session epoch, kept in <see cref="BackupOptions.DataDirectory"/>.</summary>
public interface IBackupStore
{
    BackupSettings LoadSettings();
    void SaveSettings(BackupSettings settings);
    void AppendLog(BackupLogEntryDto entry);
    /// <summary>Newest first.</summary>
    IReadOnlyList<BackupLogEntryDto> ReadLog(int max);
    DateTime? LoadSessionEpoch();
    void SaveSessionEpoch(DateTime utc);
}
