using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Backup;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Application.Identity;
using MedicalTrading.Contracts.Backup;
using MedicalTrading.Domain.Auditing;
using MedicalTrading.Infrastructure.Persistence;
using MedicalTrading.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MedicalTrading.Tests.Backup;

public sealed class BackupCoordinatorTests : IDisposable
{
    private static readonly BackupCaller Admin = new(1, "admin", "MAIN-PC", "127.0.0.1", IsLocal: true);
    private static readonly BackupCaller RemoteAdmin = Admin with { ClientMachine = "OFFICE-PC2", ClientIp = "192.168.1.20", IsLocal = false };

    private readonly string _root = Path.Combine(Path.GetTempPath(), "mt-backup-" + Guid.NewGuid().ToString("N"));
    private readonly string _folder;
    private readonly FakeClock _clock = new(new DateTime(2026, 12, 15, 18, 0, 0, DateTimeKind.Utc)); // 18:00 local (UTC zone)
    private readonly FakeEngine _engine = new();
    private readonly MemoryStore _store = new();
    private readonly FakeUserAccess _access = new();
    private readonly AppDbContext _db;
    private readonly ServiceProvider _services;
    private readonly MaintenanceState _maintenance;
    private readonly BackupCoordinator _coordinator;

    public BackupCoordinatorTests()
    {
        _folder = Directory.CreateDirectory(Path.Combine(_root, "Backups")).FullName;
        _db = TestDb.Create(clock: _clock);
        _services = new ServiceCollection()
            .AddSingleton<IApplicationDbContext>(_db)
            .AddSingleton<IUserAccessService>(_access)
            .BuildServiceProvider();
        _maintenance = new MaintenanceState(_store);
        _coordinator = new BackupCoordinator(_engine, _store, _maintenance, _services.GetRequiredService<IServiceScopeFactory>(), _clock,
            Options.Create(new BackupOptions()), NullLogger<BackupCoordinator>.Instance);
        _store.SaveSettings(new BackupSettings(_folder, new TimeOnly(20, 0), 1));
    }

    public void Dispose()
    {
        _coordinator.Dispose();
        _services.Dispose();
        _db.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string[] FilesInFolder() => [.. Directory.GetFiles(_folder).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal)];

    private async Task<BackupLogEntryDto> BackupNowAsync()
    {
        var op = _coordinator.StartManualBackup(Admin);
        await _coordinator.WhenIdleAsync();
        return _store.ReadLog(50).First(e => e.OperationId == op.Id && e.Type is BackupLogType.Manual);
    }

    // ------------------------------------------------------------ backup

    [Fact]
    public async Task Backup_now_writes_a_verified_file_and_keeps_only_the_newest()
    {
        File.WriteAllText(Path.Combine(_folder, "Backup_2026-12-14_2000.bak"), "old");
        File.WriteAllText(Path.Combine(_folder, "BeforeRestore_2026-12-01_1000.bak"), "safety");
        File.WriteAllText(Path.Combine(_folder, "notes.txt"), "not ours");

        var entry = await BackupNowAsync();

        Assert.True(entry.Succeeded, entry.Error);
        Assert.Equal("Backup_2026-12-15_1800.bak", entry.FileName);
        Assert.Equal(["Backup_2026-12-15_1800.bak", "BeforeRestore_2026-12-01_1000.bak", "notes.txt"], FilesInFolder());
        Assert.Single(_engine.Verified);
        Assert.EndsWith(".tmp", _engine.Verified[0], StringComparison.Ordinal); // verified BEFORE it becomes the .bak
        Assert.Contains(await _db.AuditLogs.ToListAsync(Ct), a => a.Action == AuditAction.SensitiveOperation && a.EntityType == "Backup.Manual");
    }

    [Fact]
    public async Task A_backup_that_fails_verification_is_removed_and_the_previous_backup_is_kept()
    {
        File.WriteAllText(Path.Combine(_folder, "Backup_2026-12-14_2000.bak"), "old");
        _engine.VerifyError = "The test restore is incomplete: table users has 1 rows instead of 2.";

        var entry = await BackupNowAsync();

        Assert.False(entry.Succeeded);
        Assert.Equal(_engine.VerifyError, entry.Error);
        Assert.Equal(["Backup_2026-12-14_2000.bak"], FilesInFolder());
        Assert.True(_coordinator.GetStatus(Admin).NeedsAttention);
    }

    [Fact]
    public async Task A_missing_folder_stops_the_automation_and_nothing_is_written_anywhere()
    {
        Directory.Delete(_folder);

        var entry = await BackupNowAsync();

        Assert.False(entry.Succeeded);
        Assert.Contains("Backup folder not found", entry.Error, StringComparison.Ordinal);
        Assert.Empty(_engine.Dumped);
        var status = _coordinator.GetStatus(Admin);
        Assert.False(status.IsAutomationRunning);
        Assert.Equal(BackupStopReason.FolderNotFound, status.StopReason);
        Assert.Null(status.NextRunUtc);
    }

    [Fact]
    public async Task Only_one_operation_runs_at_a_time()
    {
        _engine.HoldDump = new TaskCompletionSource();
        _coordinator.StartManualBackup(Admin);

        Assert.Throws<BusinessRuleException>(() => _coordinator.StartManualBackup(Admin));
        Assert.Equal(BackupOperationKind.Backup, _coordinator.GetStatus(Admin).CurrentOperation?.Kind);

        _engine.HoldDump.SetResult();
        await _coordinator.WhenIdleAsync();
        Assert.Null(_coordinator.GetStatus(Admin).CurrentOperation);
    }

    [Fact]
    public async Task Changes_are_refused_from_other_computers()
    {
        Assert.Throws<ForbiddenException>(() => _coordinator.StartManualBackup(RemoteAdmin));
        Assert.Throws<ForbiddenException>(() => _coordinator.StartRestore(new RestoreBackupRequest("C:\\x.bak", "RESTORE"), RemoteAdmin));
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            _coordinator.UpdateSettingsAsync(new UpdateBackupSettingsRequest(_folder, new TimeOnly(20, 0), 1), RemoteAdmin, Ct));
        Assert.False(_coordinator.GetStatus(RemoteAdmin).CanManageFromThisComputer);
    }

    // ------------------------------------------------------------ settings and schedule

    [Fact]
    public async Task Settings_require_an_existing_folder_and_a_valid_number_of_days()
    {
        await Assert.ThrowsAsync<ValidationException>(() => _coordinator.UpdateSettingsAsync(
            new UpdateBackupSettingsRequest(Path.Combine(_root, "missing"), new TimeOnly(20, 0), 1), Admin, Ct));
        await Assert.ThrowsAsync<ValidationException>(() => _coordinator.UpdateSettingsAsync(
            new UpdateBackupSettingsRequest("relative\\path", new TimeOnly(20, 0), 1), Admin, Ct));
        await Assert.ThrowsAsync<ValidationException>(() => _coordinator.UpdateSettingsAsync(
            new UpdateBackupSettingsRequest(_folder, new TimeOnly(20, 0), 0), Admin, Ct));
    }

    [Fact]
    public async Task Saving_settings_logs_each_change_and_wakes_the_scheduler()
    {
        var other = Directory.CreateDirectory(Path.Combine(_root, "USB")).FullName;
        var changed = _coordinator.SettingsChanged;

        var status = await _coordinator.UpdateSettingsAsync(new UpdateBackupSettingsRequest(other, new TimeOnly(21, 15), 3), Admin, Ct);

        Assert.True(changed.IsCompleted);
        Assert.Equal(other, status.Folder);
        Assert.Equal(new TimeOnly(21, 15), status.DailyTime);
        var settingLog = _store.ReadLog(10).Where(e => e.Type == BackupLogType.SettingsChanged).ToList();
        Assert.Equal(["KeepDays", "DailyTime", "Folder"], settingLog.Select(e => e.Setting));
        Assert.Equal("20:00", settingLog.Single(e => e.Setting == "DailyTime").OldValue);
    }

    [Fact]
    public async Task Missed_backup_rules()
    {
        // Start-up at 18:00: yesterday's 20:00 backup never ran -> run it now.
        Assert.True(_coordinator.TakeDueRun(_clock.UtcNow));

        // It ran and failed (folder problem): the scheduler does not retry it in a loop...
        Directory.Delete(_folder);
        await _coordinator.RunAutomaticAsync(Ct);
        Assert.False(_coordinator.TakeDueRun(_clock.UtcNow));

        // ...but saving a valid folder runs it again immediately.
        Directory.CreateDirectory(_folder);
        await _coordinator.UpdateSettingsAsync(new UpdateBackupSettingsRequest(_folder, new TimeOnly(20, 0), 1), Admin, Ct);
        Assert.True(_coordinator.TakeDueRun(_clock.UtcNow));
        await _coordinator.RunAutomaticAsync(Ct);
        Assert.False(_coordinator.TakeDueRun(_clock.UtcNow));

        // Next scheduled run is today 20:00; at 20:00 it is due.
        Assert.Equal(new DateTime(2026, 12, 15, 20, 0, 0, DateTimeKind.Utc), _coordinator.NextRunUtc(_clock.UtcNow));
        _clock.UtcNow = new DateTime(2026, 12, 15, 20, 0, 0, DateTimeKind.Utc);
        Assert.True(_coordinator.TakeDueRun(_clock.UtcNow));
    }

    // ------------------------------------------------------------ restore

    private string ExistingBackup()
    {
        var path = Path.Combine(_folder, "Backup_2026-12-10_2000.bak");
        File.WriteAllText(path, "dump");
        return path;
    }

    private async Task<BackupLogEntryDto> RestoreAsync(string path)
    {
        var op = _coordinator.StartRestore(new RestoreBackupRequest(path, "استعادة"), Admin);
        await _coordinator.WhenIdleAsync();
        return _store.ReadLog(50).First(e => e.OperationId == op.Id && e.Type == BackupLogType.Restore);
    }

    [Fact]
    public async Task Restore_takes_a_safety_backup_restores_and_ends_every_session()
    {
        var file = ExistingBackup();
        _engine.OnRestore = _ => Assert.True(_maintenance.IsActive); // others are locked out while it runs

        var entry = await RestoreAsync(file);

        Assert.True(entry.Succeeded, entry.Error);
        Assert.Equal([file], _engine.Restored);
        Assert.Contains("BeforeRestore_2026-12-15_1800.bak", FilesInFolder());
        Assert.False(_maintenance.IsActive);
        Assert.Equal(_clock.UtcNow, _maintenance.SessionEpochUtc);
        Assert.Equal(1, _access.InvalidateAllCalls);
    }

    [Fact]
    public async Task Restore_needs_the_confirmation_word_and_an_existing_bak_file()
    {
        var file = ExistingBackup();
        Assert.Throws<ValidationException>(() => _coordinator.StartRestore(new RestoreBackupRequest(file, "yes"), Admin));
        Assert.Throws<ValidationException>(() => _coordinator.StartRestore(new RestoreBackupRequest(Path.Combine(_folder, "nope.bak"), "RESTORE"), Admin));
        var text = Path.Combine(_folder, "notes.txt");
        File.WriteAllText(text, "x");
        Assert.Throws<ValidationException>(() => _coordinator.StartRestore(new RestoreBackupRequest(text, "RESTORE"), Admin));
        await _coordinator.WhenIdleAsync();
        Assert.Empty(_engine.Restored);
    }

    [Fact]
    public async Task An_invalid_backup_file_changes_nothing()
    {
        var file = ExistingBackup();
        _engine.VerifyError = "This file is not a backup made by this program (no MySQL dump header).";

        var entry = await RestoreAsync(file);

        Assert.False(entry.Succeeded);
        Assert.StartsWith("The backup file is not valid, so nothing was changed.", entry.Error, StringComparison.Ordinal);
        Assert.Empty(_engine.Restored);
        Assert.Empty(_engine.Dumped); // no safety backup either
        Assert.Null(_maintenance.SessionEpochUtc);
    }

    [Fact]
    public async Task A_failed_restore_returns_to_the_safety_backup()
    {
        var file = ExistingBackup();
        _engine.RestoreFailures = 1;

        var entry = await RestoreAsync(file);

        Assert.False(entry.Succeeded);
        Assert.Contains("returned to its state before the restore", entry.Error, StringComparison.Ordinal);
        Assert.Equal(2, _engine.Restored.Count);
        Assert.Equal("BeforeRestore_2026-12-15_1800.bak", Path.GetFileName(_engine.Restored[1]));
        Assert.False(_maintenance.IsActive);
        Assert.Null(_maintenance.SessionEpochUtc); // same data as before: sessions stay valid
    }

    [Fact]
    public async Task If_even_the_return_fails_the_system_stays_in_maintenance()
    {
        var file = ExistingBackup();
        _engine.RestoreFailures = 2;

        var entry = await RestoreAsync(file);

        Assert.False(entry.Succeeded);
        Assert.Contains("could not be returned automatically", entry.Error, StringComparison.Ordinal);
        Assert.True(_maintenance.IsActive);
    }

    // ------------------------------------------------------------ fakes

    private sealed class FakeEngine : IBackupEngine
    {
        public List<string> Dumped { get; } = [];
        public List<string> Verified { get; } = [];
        public List<string> Restored { get; } = [];
        public string? VerifyError { get; set; }
        public int RestoreFailures { get; set; }
        public TaskCompletionSource? HoldDump { get; set; }
        public Action<string>? OnRestore { get; set; }

        public async Task DumpAsync(string targetFile, CancellationToken cancellationToken)
        {
            if (HoldDump is not null) await HoldDump.Task;
            Dumped.Add(targetFile);
            await File.WriteAllTextAsync(targetFile, "-- MySQL dump", cancellationToken);
        }

        public Task VerifyAsync(string file, CancellationToken cancellationToken)
        {
            Verified.Add(file);
            return VerifyError is null ? Task.CompletedTask : throw new BackupException(VerifyError);
        }

        public Task RestoreAsync(string file, CancellationToken cancellationToken)
        {
            Restored.Add(file);
            OnRestore?.Invoke(file);
            if (RestoreFailures-- > 0) throw new BackupException("Loading the backup into MySQL failed: ERROR 1146");
            return Task.CompletedTask;
        }
    }

    private sealed class MemoryStore : IBackupStore
    {
        private readonly List<BackupLogEntryDto> _log = [];
        private BackupSettings _settings = BackupSettings.Default;
        private DateTime? _epoch;

        public BackupSettings LoadSettings() => _settings;
        public void SaveSettings(BackupSettings settings) => _settings = settings;
        public void AppendLog(BackupLogEntryDto entry) { lock (_log) _log.Add(entry); }
        public IReadOnlyList<BackupLogEntryDto> ReadLog(int max) { lock (_log) return [.. Enumerable.Reverse(_log).Take(max)]; }
        public DateTime? LoadSessionEpoch() => _epoch;
        public void SaveSessionEpoch(DateTime utc) => _epoch = utc;
    }

    private sealed class FakeUserAccess : IUserAccessService
    {
        public int InvalidateAllCalls { get; private set; }
        public Task<UserAccess?> GetAsync(long userId, CancellationToken cancellationToken = default) => Task.FromResult<UserAccess?>(null);
        public void Invalidate(long userId) { }
        public void InvalidateAll() => InvalidateAllCalls++;
    }
}

public sealed class BackupLogFailureTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mt-blf-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    /// <summary>Found on 2026-12-15: with an unwritable log the scheduler started the daily backup every few seconds.</summary>
    [Fact]
    public async Task An_unwritable_backup_log_does_not_make_the_scheduler_repeat_the_backup()
    {
        var clock = new FakeClock(new DateTime(2026, 12, 15, 21, 0, 0, DateTimeKind.Utc));
        var store = new ReadOnlyLogStore(new BackupSettings(Directory.CreateDirectory(Path.Combine(_root, "b")).FullName, new TimeOnly(20, 0), 1));
        await using var services = new ServiceCollection().BuildServiceProvider();
        using var coordinator = new BackupCoordinator(new NullEngine(), store, new MaintenanceState(store),
            services.GetRequiredService<IServiceScopeFactory>(), clock, Options.Create(new BackupOptions()), NullLogger<BackupCoordinator>.Instance);

        Assert.True(coordinator.TakeDueRun(clock.UtcNow));
        await coordinator.RunAutomaticAsync(TestContext.Current.CancellationToken);

        Assert.False(coordinator.TakeDueRun(clock.UtcNow));
        clock.UtcNow = clock.UtcNow.AddMinutes(5);
        Assert.False(coordinator.TakeDueRun(clock.UtcNow));
    }

    private sealed class NullEngine : IBackupEngine
    {
        public Task DumpAsync(string targetFile, CancellationToken cancellationToken) => File.WriteAllTextAsync(targetFile, "x", cancellationToken);
        public Task VerifyAsync(string file, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task RestoreAsync(string file, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class ReadOnlyLogStore(BackupSettings settings) : IBackupStore
    {
        public BackupSettings LoadSettings() => settings;
        public void SaveSettings(BackupSettings value) { }
        public void AppendLog(BackupLogEntryDto entry) => throw new UnauthorizedAccessException("Access to the path is denied.");
        public IReadOnlyList<BackupLogEntryDto> ReadLog(int max) => [];
        public DateTime? LoadSessionEpoch() => null;
        public void SaveSessionEpoch(DateTime utc) { }
    }
}
