using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Backup;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Application.Identity;
using MedicalTrading.Application.Notifications;
using MedicalTrading.Application.Settings;
using MedicalTrading.Contracts.Backup;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Contracts.Notifications;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Contracts.Settings;
using MedicalTrading.Tests.Inventory;
using MedicalTrading.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MedicalTrading.Tests.Notifications;

public sealed class NotificationTests : IDisposable
{
    // User 1 requests; users 2 and 4 can approve; user 3 can only view inventory.
    private readonly InventoryTestContext _t = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public NotificationTests()
    {
        HashSet<string> viewer = [Permissions.Inventory.View];
        HashSet<string> approver = [Permissions.Inventory.View, Permissions.Inventory.AdjustmentsApprove];
        _t.Access.PermissionsByUser[1] = [Permissions.Inventory.View, Permissions.Inventory.AdjustmentsRequest];
        _t.Access.PermissionsByUser[2] = approver;
        _t.Access.PermissionsByUser[3] = viewer;
        _t.Access.PermissionsByUser[4] = [.. approver];
    }

    public void Dispose() => _t.Dispose();

    private async Task<StockAdjustmentDto> RequestAsync()
    {
        _t.Use(1);
        var p = await _t.ProductAsync();
        await _t.ReceiveAsync(p.Id, 10, 1m, _t.Today.AddYears(1));
        var batchId = (await _t.Db.StockBatches.SingleAsync(Ct)).Id;
        return await _t.Stock.RequestAdjustmentAsync(
            new CreateStockAdjustmentRequest(AdjustmentReasonDto.Damaged, null, [new(batchId, -2)], Guid.NewGuid()), Ct);
    }

    private async Task<(NotificationSummaryDto Summary, IReadOnlyList<NotificationDto> All)> AsUserAsync(long userId)
    {
        _t.Use(userId);
        return (await _t.Notifications.GetSummaryAsync(Ct), await _t.Notifications.GetAsync(false, 50, null, Ct));
    }

    [Fact]
    public async Task An_adjustment_request_notifies_everyone_who_can_approve_it()
    {
        var request = await RequestAsync();

        var approver = await AsUserAsync(2);
        Assert.Equal((1, 1), (approver.Summary.UnreadCount, approver.Summary.OpenApprovals));
        var n = Assert.Single(approver.All);
        Assert.Equal(NotificationTypeDto.AdjustmentPendingApproval, n.Type);
        Assert.Equal(request.Number, n.Values["number"]);
        Assert.Equal(("StockAdjustment", request.Id), (n.EntityType, n.EntityId));

        Assert.Equal(1, (await AsUserAsync(4)).Summary.OpenApprovals);
        Assert.Empty((await AsUserAsync(3)).All); // cannot approve: does not see it
    }

    [Fact]
    public async Task A_permission_given_later_shows_the_waiting_approvals_at_once()
    {
        await RequestAsync();
        Assert.Empty((await AsUserAsync(3)).All);

        _t.Access.PermissionsByUser[3].Add(Permissions.Inventory.AdjustmentsApprove);

        Assert.Equal(1, (await AsUserAsync(3)).Summary.OpenApprovals);
    }

    [Fact]
    public async Task Once_one_approver_decides_it_is_closed_for_everyone_and_the_requester_is_told()
    {
        var request = await RequestAsync();

        _t.Use(2);
        await _t.Stock.ApproveAdjustmentAsync(request.Id, new DecideAdjustmentRequest("ok", request.Version), Ct);

        var other = await AsUserAsync(4);
        Assert.Equal((0, 0), (other.Summary.UnreadCount, other.Summary.OpenApprovals));
        var closed = Assert.Single(other.All);
        Assert.True(closed.IsClosed);
        Assert.Equal("Approved", closed.ClosedNote);

        var requester = await AsUserAsync(1);
        var decided = Assert.Single(requester.All, n => n.Type == NotificationTypeDto.AdjustmentDecided);
        Assert.Equal(("Approved", "ok"), (decided.Values["status"], decided.Values["note"]));
        Assert.Equal(1, requester.Summary.UnreadCount);
    }

    [Fact]
    public async Task Rejection_is_also_reported_but_not_to_someone_who_decided_their_own_request()
    {
        var first = await RequestAsync();
        _t.Use(2);
        await _t.Stock.RejectAdjustmentAsync(first.Id, new DecideAdjustmentRequest("wrong count", first.Version), Ct);
        Assert.Equal("Rejected", Assert.Single((await AsUserAsync(1)).All, n => n.Type == NotificationTypeDto.AdjustmentDecided).Values["status"]);

        // An administrator approving their own request gets no "decided" message.
        _t.Use(2);
        var batchId = (await _t.Db.StockBatches.SingleAsync(Ct)).Id;
        var own = await _t.Stock.RequestAdjustmentAsync(new CreateStockAdjustmentRequest(AdjustmentReasonDto.Lost, null, [new(batchId, -1)], Guid.NewGuid()), Ct);
        _t.Permissions.IsAdministrator = true;
        await _t.Stock.ApproveAdjustmentAsync(own.Id, new DecideAdjustmentRequest(null, own.Version), Ct);
        Assert.DoesNotContain((await AsUserAsync(2)).All, n => n.Type == NotificationTypeDto.AdjustmentDecided);
    }

    [Fact]
    public async Task Read_state_is_per_user()
    {
        await RequestAsync();
        _t.Use(2);
        await _t.Notifications.MarkAllReadAsync(Ct);

        Assert.Equal(0, (await AsUserAsync(2)).Summary.UnreadCount);
        Assert.Equal(1, (await AsUserAsync(4)).Summary.UnreadCount);
        Assert.True(Assert.Single((await AsUserAsync(2)).All).IsRead);
    }

    [Fact]
    public async Task A_refused_request_creates_no_notification()
    {
        _t.Use(1);
        var p = await _t.ProductAsync();
        await _t.ReceiveAsync(p.Id, 1, 1m, _t.Today.AddYears(1));
        var batchId = (await _t.Db.StockBatches.SingleAsync(Ct)).Id;
        await Assert.ThrowsAsync<ValidationException>(() => _t.Stock.RequestAdjustmentAsync(
            new CreateStockAdjustmentRequest(AdjustmentReasonDto.Damaged, null, [new(batchId, -5)], Guid.NewGuid()), Ct));

        Assert.Empty(await _t.Db.Notifications.ToListAsync(Ct));
    }

    [Fact]
    public async Task Deleting_the_product_closes_its_waiting_approval()
    {
        var request = await RequestAsync();
        _t.Use(1);
        _t.Permissions.IsAdministrator = true;
        await _t.Purge.ResetAsync(new ResetInventoryRequest("DELETE"), Ct);

        Assert.Equal(0, (await AsUserAsync(2)).Summary.OpenApprovals);
    }

    [Fact]
    public async Task Daily_stock_alerts_are_created_once_a_day_and_replaced_the_next_day()
    {
        _t.Use(1);
        var low = await _t.ProductAsync("Low", minStock: 10);
        await _t.ReceiveAsync(low.Id, 3, 1m, _t.Today.AddDays(10)); // low stock and expiring soon

        await _t.Alerts.RunAsync(Ct);
        await _t.Alerts.RunAsync(Ct); // same day: nothing new
        var types = await _t.Db.Notifications.Select(n => n.Type).ToListAsync(Ct);
        Assert.Equal(2, types.Count(t => t is Domain.Notifications.NotificationType.LowStock or Domain.Notifications.NotificationType.ExpiringStock));

        _t.Clock.UtcNow = _t.Clock.UtcNow.AddDays(1);
        await _t.Alerts.RunAsync(Ct);
        var lowAlerts = await _t.Db.Notifications.Where(n => n.Type == Domain.Notifications.NotificationType.LowStock).ToListAsync(Ct);
        Assert.Equal(2, lowAlerts.Count);
        Assert.Single(lowAlerts, n => n.ClosedAtUtc == null); // yesterday's was replaced
        var expiring = (await AsUserAsync(3)).All.First(n => n.Type == NotificationTypeDto.ExpiringStock && !n.IsClosed);
        Assert.Equal(("0", "1"), (expiring.Values["expired"], expiring.Values["soon"]));
    }

    [Fact]
    public async Task The_rate_alert_goes_to_rate_managers_and_closes_when_a_rate_is_set()
    {
        _t.Access.PermissionsByUser[5] = [Permissions.Rates.Manage];
        _t.Use(5);
        await _t.Alerts.RunAsync(Ct);
        var alert = Assert.Single((await AsUserAsync(5)).All);
        Assert.Equal(NotificationTypeDto.ExchangeRateNotSet, alert.Type);

        _t.Use(5);
        await new ExchangeRateService(_t.Db, _t.Clock, _t.Notifications).SetAsync(new SetExchangeRateRequest(5000m, null), Ct);

        Assert.True(Assert.Single((await AsUserAsync(5)).All).IsClosed);
        await _t.Alerts.RunAsync(Ct); // rate set today: no new alert
        Assert.Single((await AsUserAsync(5)).All);
    }
}

public sealed class BackupNotificationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mt-bn-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task A_failed_backup_alerts_administrators_and_the_next_success_closes_it()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new FakeClock(new DateTime(2026, 12, 15, 18, 0, 0, DateTimeKind.Utc));
        await using var db = TestDb.Create(new TestUser(1, "admin"), clock);
        var access = new FakeAccess();
        await using var services = new ServiceCollection()
            .AddSingleton<IApplicationDbContext>(db)
            .AddSingleton<IUserAccessService>(access)
            .AddSingleton<INotificationSink>(new NotificationService(db, new TestUser(null, null), access, clock))
            .BuildServiceProvider();
        var store = new TestStore();
        store.SaveSettings(new BackupSettings(Path.Combine(_root, "missing"), new TimeOnly(20, 0), 1));
        using var coordinator = new BackupCoordinator(new OkEngine(), store, new MaintenanceState(store),
            services.GetRequiredService<IServiceScopeFactory>(), clock, Options.Create(new BackupOptions()), NullLogger<BackupCoordinator>.Instance);

        await coordinator.RunAutomaticAsync(ct); // folder missing: fails
        await coordinator.RunAutomaticAsync(ct); // fails again the same day: still one alert
        var alerts = await db.Notifications.ToListAsync(ct);
        var alert = Assert.Single(alerts);
        Assert.Equal((Domain.Notifications.NotificationType.BackupProblem, Permissions.Administration.Backup), (alert.Type, alert.RequiredPermission));

        Directory.CreateDirectory(Path.Combine(_root, "missing"));
        await coordinator.RunAutomaticAsync(ct);
        Assert.NotNull((await db.Notifications.SingleAsync(ct)).ClosedAtUtc);
    }

    private sealed class OkEngine : IBackupEngine
    {
        public Task DumpAsync(string targetFile, CancellationToken cancellationToken) => File.WriteAllTextAsync(targetFile, "x", cancellationToken);
        public Task VerifyAsync(string file, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task RestoreAsync(string file, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class TestStore : IBackupStore
    {
        private readonly List<BackupLogEntryDto> _log = [];
        private BackupSettings _settings = BackupSettings.Default;
        public BackupSettings LoadSettings() => _settings;
        public void SaveSettings(BackupSettings settings) => _settings = settings;
        public void AppendLog(BackupLogEntryDto entry) => _log.Add(entry);
        public IReadOnlyList<BackupLogEntryDto> ReadLog(int max) => [.. Enumerable.Reverse(_log).Take(max)];
        public DateTime? LoadSessionEpoch() => null;
        public void SaveSessionEpoch(DateTime utc) { }
    }
}

public sealed class NotificationSignalTests
{
    private sealed class CountingSignal : INotificationSignal
    {
        public int Count { get; private set; }
        public void Changed() => Count++;
    }

    [Fact]
    public async Task Clients_are_signalled_once_per_save_that_changes_notifications_and_not_otherwise()
    {
        var ct = TestContext.Current.CancellationToken;
        var signal = new CountingSignal();
        var options = new DbContextOptionsBuilder<Infrastructure.Persistence.AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        await using var db = new Infrastructure.Persistence.AppDbContext(options, new TestUser(), TimeProvider.System, signal);

        db.ProductCategories.Add(new Domain.Inventory.ProductCategory { NameAr = "x" });
        await db.SaveChangesAsync(ct);
        Assert.Equal(0, signal.Count); // nothing about notifications

        db.Notifications.Add(new Domain.Notifications.Notification { Type = Domain.Notifications.NotificationType.LowStock, RequiredPermission = "p" });
        db.Notifications.Add(new Domain.Notifications.Notification { Type = Domain.Notifications.NotificationType.ExpiringStock, RequiredPermission = "p" });
        await db.SaveChangesAsync(ct);
        Assert.Equal(1, signal.Count);

        (await db.Notifications.FirstAsync(ct)).ClosedAtUtc = DateTime.UtcNow; // closing also changes what users see
        await db.SaveChangesAsync(ct);
        Assert.Equal(2, signal.Count);
    }
}
