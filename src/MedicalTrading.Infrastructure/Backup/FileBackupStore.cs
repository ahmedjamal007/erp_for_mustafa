using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using MedicalTrading.Application.Backup;
using MedicalTrading.Contracts.Backup;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MedicalTrading.Infrastructure.Backup;

/// <summary>
/// Backup settings, log and session epoch as files in <see cref="BackupOptions.DataDirectory"/>, outside the
/// database, so restoring a backup never brings back an old folder or an old history (plan 01 §6).
/// </summary>
internal sealed class FileBackupStore(IOptions<BackupOptions> options, ILogger<FileBackupStore> logger) : IBackupStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly Lock _gate = new();

    private string Folder => Directory.CreateDirectory(options.Value.DataDirectory).FullName;
    private string SettingsPath => Path.Combine(Folder, "backup-settings.json");
    private string LogPath => Path.Combine(Folder, "backup-log.jsonl");
    private string EpochPath => Path.Combine(Folder, "session-epoch.txt");

    public BackupSettings LoadSettings()
    {
        lock (_gate)
        {
            var path = SettingsPath;
            if (!File.Exists(path))
                return BackupSettings.Default;
            try
            {
                return JsonSerializer.Deserialize<BackupSettings>(File.ReadAllText(path), Json) ?? BackupSettings.Default;
            }
            catch (JsonException ex)
            {
                logger.LogError(ex, "The backup settings file {Path} is damaged; using the defaults", path);
                return BackupSettings.Default;
            }
        }
    }

    public void SaveSettings(BackupSettings settings)
    {
        lock (_gate)
        {
            // Write then rename, so a power cut never leaves a half-written settings file.
            var path = SettingsPath;
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(settings, Json));
            File.Move(path + ".tmp", path, overwrite: true);
        }
    }

    public void AppendLog(BackupLogEntryDto entry)
    {
        lock (_gate)
            File.AppendAllText(LogPath, JsonSerializer.Serialize(entry, Json) + "\n");
    }

    public IReadOnlyList<BackupLogEntryDto> ReadLog(int max)
    {
        lock (_gate)
        {
            var path = LogPath;
            if (!File.Exists(path))
                return [];
            var newest = new Queue<BackupLogEntryDto>(max + 1);
            foreach (var line in File.ReadLines(path))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    if (JsonSerializer.Deserialize<BackupLogEntryDto>(line, Json) is { } entry)
                    {
                        newest.Enqueue(entry);
                        if (newest.Count > max) newest.Dequeue();
                    }
                }
                catch (JsonException)
                {
                    // A line cut by a power failure: skip it, keep the rest of the history.
                }
            }
            return [.. newest.Reverse()];
        }
    }

    public DateTime? LoadSessionEpoch()
    {
        lock (_gate)
        {
            var path = EpochPath;
            return File.Exists(path)
                && DateTime.TryParse(File.ReadAllText(path).Trim(), CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var epoch)
                ? epoch
                : null;
        }
    }

    public void SaveSessionEpoch(DateTime utc)
    {
        lock (_gate)
            File.WriteAllText(EpochPath, utc.ToString("O", CultureInfo.InvariantCulture));
    }
}
