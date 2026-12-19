using System.IO.Compression;
using System.Text;
using MedicalTrading.Application.Backup;
using MedicalTrading.Contracts.Backup;
using MedicalTrading.Infrastructure.Backup;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MedicalTrading.Tests.Backup;

public sealed class BackupFileNamesTests
{
    [Fact]
    public void Names_follow_the_requirement_and_parse_back()
    {
        var at = new DateTime(2026, 12, 15, 20, 0, 0);
        Assert.Equal("Backup_2026-12-15_2000.bak", BackupFileNames.For(at, safety: false));
        Assert.Equal("BeforeRestore_2026-12-15_2000.bak", BackupFileNames.For(at, safety: true));

        Assert.True(BackupFileNames.TryParse("BeforeRestore_2026-12-15_1430.bak", out var parsed, out var safety));
        Assert.True(safety);
        Assert.Equal(new DateTime(2026, 12, 15, 14, 30, 0), parsed);
    }

    [Theory]
    [InlineData("backup_2026-12-15_2000.bak")] // different case
    [InlineData("Backup_2026-12-15_2000.bak.old")]
    [InlineData("Backup_2026-12-15_2000.tmp")]
    [InlineData("Backup_2026-12-15.bak")]
    [InlineData("Backup_2026-13-45_2000.bak")] // not a date
    [InlineData("my-notes.bak")]
    public void Other_files_are_not_backups(string name) =>
        Assert.False(BackupFileNames.TryParse(name, out _, out _));

    private static readonly string[] Folder =
    [
        "Backup_2026-12-12_2000.bak",
        "Backup_2026-12-13_2000.bak",
        "Backup_2026-12-14_0900.bak",
        "Backup_2026-12-14_2000.bak",
        "Backup_2026-12-15_1000.bak",
        "Backup_2026-12-15_2000.bak", // the new one
        "BeforeRestore_2026-12-01_1000.bak",
        "customer-list.xlsx",
        "backup.log",
    ];

    [Fact]
    public void Keeping_one_day_keeps_only_the_newest_backup()
    {
        var delete = BackupFileNames.SelectForDeletion(Folder, "Backup_2026-12-15_2000.bak", new DateOnly(2026, 12, 15), keepDays: 1);

        Assert.Equal(
            ["Backup_2026-12-12_2000.bak", "Backup_2026-12-13_2000.bak", "Backup_2026-12-14_0900.bak",
             "Backup_2026-12-14_2000.bak", "Backup_2026-12-15_1000.bak"],
            delete.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Keeping_three_days_keeps_the_newest_backup_of_each_day()
    {
        var delete = BackupFileNames.SelectForDeletion(Folder, "Backup_2026-12-15_2000.bak", new DateOnly(2026, 12, 15), keepDays: 3);

        Assert.Equal(["Backup_2026-12-12_2000.bak", "Backup_2026-12-14_0900.bak", "Backup_2026-12-15_1000.bak"],
            delete.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Safety_backups_and_other_files_are_never_deleted()
    {
        var delete = BackupFileNames.SelectForDeletion(Folder, "Backup_2026-12-15_2000.bak", new DateOnly(2026, 12, 15), keepDays: 1);

        Assert.DoesNotContain("BeforeRestore_2026-12-01_1000.bak", delete);
        Assert.DoesNotContain("customer-list.xlsx", delete);
        Assert.DoesNotContain("backup.log", delete);
    }

    [Theory]
    [InlineData("2026-12-15 19:59", "2026-12-14 20:00", "2026-12-15 20:00")]
    [InlineData("2026-12-15 20:00", "2026-12-15 20:00", "2026-12-16 20:00")]
    [InlineData("2026-12-15 23:30", "2026-12-15 20:00", "2026-12-16 20:00")]
    public void Schedule_occurrences(string now, string last, string next)
    {
        var at = DateTime.Parse(now, System.Globalization.CultureInfo.InvariantCulture);
        var time = new TimeOnly(20, 0);
        Assert.Equal(DateTime.Parse(last, System.Globalization.CultureInfo.InvariantCulture), BackupSchedule.LastOccurrence(at, time));
        Assert.Equal(DateTime.Parse(next, System.Globalization.CultureInfo.InvariantCulture), BackupSchedule.NextOccurrence(at, time));
    }

    [Theory]
    [InlineData("RESTORE", true)]
    [InlineData("  restore ", true)]
    [InlineData("استعادة", true)]
    [InlineData("RESTOR", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Restore_confirmation_word(string? text, bool ok) => Assert.Equal(ok, RestoreConfirmation.Matches(text));
}

public sealed class DumpReaderTests
{
    [Theory]
    [InlineData("(1,'a'),(2,'b');", 2)]
    [InlineData("(1,'it''s (not) a row'),(2,'x\\'),(y');", 2)]
    [InlineData("(1,'back\\\\slash'),(2,NULL),(3,0x2829);", 3)]
    [InlineData("(1,'(((');", 1)]
    public void Counts_rows_and_ignores_brackets_inside_strings(string values, long expected) =>
        Assert.Equal(expected, DumpReader.CountRows(values, 0));

    [Fact]
    public async Task Reads_markers_and_rows_per_table()
    {
        const string dump = """
            -- MySQL dump 10.13  Distrib 9.7.0, for Win64 (x86_64)
            --
            CREATE TABLE `users` (
              `id` bigint NOT NULL
            );
            CREATE TABLE `empty_table` (
              `id` bigint NOT NULL
            );
            INSERT INTO `users` VALUES (1,'a'),(2,'b');
            INSERT INTO `users` VALUES (3,'c');
            CREATE TABLE `__ef_migrations_history` (`MigrationId` varchar(150));
            INSERT INTO `__ef_migrations_history` VALUES ('20261215095738_InitialFoundation','10.0.0');

            -- Dump completed on 2026-12-15 20:00:01
            """;
        var summary = await DumpReader.ReadAsync(new MemoryStream(Encoding.UTF8.GetBytes(dump)), TestContext.Current.CancellationToken);

        Assert.True(summary.HasHeader);
        Assert.True(summary.IsComplete);
        Assert.Equal(3, summary.RowsByTable["users"]);
        Assert.Equal(0, summary.RowsByTable["empty_table"]);
        Assert.Equal(1, summary.RowsByTable["__ef_migrations_history"]);
    }

    [Fact]
    public async Task A_truncated_dump_is_not_complete()
    {
        var summary = await DumpReader.ReadAsync(
            new MemoryStream(Encoding.UTF8.GetBytes("-- MySQL dump 10.13\nINSERT INTO `users` VALUES (1,'a'")), TestContext.Current.CancellationToken);
        Assert.False(summary.IsComplete);
    }

    [Fact]
    public async Task A_damaged_compressed_file_is_detected()
    {
        var compressed = new MemoryStream();
        await using (var gzip = new GZipStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            await gzip.WriteAsync(Encoding.UTF8.GetBytes(new string('x', 10_000) + "\n-- Dump completed"), TestContext.Current.CancellationToken);
        var bytes = compressed.ToArray();
        bytes[bytes.Length / 2] ^= 0xFF; // corrupt the middle

        await Assert.ThrowsAnyAsync<InvalidDataException>(() =>
            DumpReader.ReadAsync(new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress), TestContext.Current.CancellationToken));
    }
}

public sealed class FileBackupStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mt-store-" + Guid.NewGuid().ToString("N"));
    private readonly FileBackupStore _store;

    public FileBackupStoreTests() =>
        _store = new FileBackupStore(Options.Create(new BackupOptions { DataDirectory = _dir }), NullLogger<FileBackupStore>.Instance);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Settings_default_then_round_trip()
    {
        Assert.Equal(BackupSettings.Default, _store.LoadSettings());

        var settings = new BackupSettings(@"D:\Backups", new TimeOnly(21, 30), 3);
        _store.SaveSettings(settings);

        Assert.Equal(settings, _store.LoadSettings());
    }

    [Fact]
    public void Log_returns_newest_first_and_skips_a_damaged_line()
    {
        for (var i = 1; i <= 3; i++)
            _store.AppendLog(new BackupLogEntryDto(new DateTime(2026, 12, i, 20, 0, 0, DateTimeKind.Utc), BackupLogType.Automatic,
                true, $"Backup_{i}.bak", 10, 1, "Automatic backup", "MAIN-PC", null));
        File.AppendAllText(Path.Combine(_dir, "backup-log.jsonl"), "{\"atUtc\":\"2026-12-0"); // power cut mid-write

        var log = _store.ReadLog(2);

        Assert.Equal(["Backup_3.bak", "Backup_2.bak"], log.Select(e => e.FileName));
        Assert.Equal(BackupLogType.Automatic, log[0].Type);
    }

    [Fact]
    public void Session_epoch_round_trip()
    {
        Assert.Null(_store.LoadSessionEpoch());
        var epoch = new DateTime(2026, 12, 15, 12, 34, 56, DateTimeKind.Utc);
        _store.SaveSessionEpoch(epoch);
        Assert.Equal(epoch, _store.LoadSessionEpoch());
    }
}
