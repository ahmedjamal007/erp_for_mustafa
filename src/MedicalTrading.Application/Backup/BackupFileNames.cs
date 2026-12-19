using System.Globalization;
using System.Text.RegularExpressions;

namespace MedicalTrading.Application.Backup;

/// <summary>
/// Backup file naming and retention (plan 01 §2). Only files that match the daily-backup pattern exactly are
/// ever deleted; safety backups (BeforeRestore_*) and every other file in the folder are left alone.
/// </summary>
public static partial class BackupFileNames
{
    public const string Extension = ".bak";
    public const string TempExtension = ".tmp";
    private const string BackupPrefix = "Backup_";
    private const string SafetyPrefix = "BeforeRestore_";
    private const string StampFormat = "yyyy-MM-dd_HHmm";

    [GeneratedRegex(@"^Backup_(\d{4}-\d{2}-\d{2}_\d{4})\.bak$", RegexOptions.CultureInvariant)]
    private static partial Regex BackupPattern();

    [GeneratedRegex(@"^BeforeRestore_(\d{4}-\d{2}-\d{2}_\d{4})\.bak$", RegexOptions.CultureInvariant)]
    private static partial Regex SafetyPattern();

    /// <summary>e.g. Backup_2026-12-15_2000.bak (Main Computer local time).</summary>
    public static string For(DateTime local, bool safety) =>
        (safety ? SafetyPrefix : BackupPrefix) + local.ToString(StampFormat, CultureInfo.InvariantCulture) + Extension;

    /// <returns>True for a daily/manual backup or a safety backup made by this program.</returns>
    public static bool TryParse(string fileName, out DateTime local, out bool safety)
    {
        local = default;
        safety = false;
        var match = BackupPattern().Match(fileName);
        if (!match.Success)
        {
            match = SafetyPattern().Match(fileName);
            safety = match.Success;
        }
        return match.Success && DateTime.TryParseExact(match.Groups[1].Value, StampFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out local);
    }

    /// <summary>
    /// Keep the backups of the last <paramref name="keepDays"/> days (today included), only the newest of each day,
    /// and always <paramref name="newest"/>. Returns the file names to delete.
    /// </summary>
    public static IReadOnlyList<string> SelectForDeletion(IEnumerable<string> fileNames, string newest, DateOnly today, int keepDays)
    {
        var backups = fileNames
            .Select(name => (name, ok: TryParse(name, out var at, out var safety) && !safety, at))
            .Where(f => f.ok)
            .ToList();

        var firstKeptDay = today.AddDays(-(Math.Max(keepDays, 1) - 1));
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { newest };
        foreach (var day in backups.Where(f => DateOnly.FromDateTime(f.at) >= firstKeptDay).GroupBy(f => DateOnly.FromDateTime(f.at)))
            keep.Add(day.OrderByDescending(f => f.at).ThenByDescending(f => f.name, StringComparer.Ordinal).First().name);

        return [.. backups.Select(f => f.name).Where(name => !keep.Contains(name))];
    }
}

/// <summary>When the daily backup runs, in the Main Computer's local time.</summary>
public static class BackupSchedule
{
    /// <summary>The most recent scheduled time at or before <paramref name="nowLocal"/>.</summary>
    public static DateTime LastOccurrence(DateTime nowLocal, TimeOnly dailyTime)
    {
        var today = nowLocal.Date + dailyTime.ToTimeSpan();
        return today <= nowLocal ? today : today.AddDays(-1);
    }

    /// <summary>The next scheduled time strictly after <paramref name="nowLocal"/>.</summary>
    public static DateTime NextOccurrence(DateTime nowLocal, TimeOnly dailyTime)
    {
        var today = nowLocal.Date + dailyTime.ToTimeSpan();
        return today > nowLocal ? today : today.AddDays(1);
    }

    /// <summary>Converts a local wall-clock time to UTC, moving past a time skipped by a daylight-saving change.</summary>
    public static DateTime ToUtc(DateTime local, TimeZoneInfo zone)
    {
        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(unspecified))
            unspecified = unspecified.AddMinutes(30);
        return TimeZoneInfo.ConvertTimeToUtc(unspecified, zone);
    }
}
