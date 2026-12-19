using MedicalTrading.Application.Backup;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Application.Inventory;
using MedicalTrading.Application.Sales;
using MedicalTrading.Contracts.Backup;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Domain.Notifications;
using MedicalTrading.Domain.Settings;
using MedicalTrading.Domain.Treasury;
using Microsoft.EntityFrameworkCore;
using static MedicalTrading.Tests.Sales.SalesTestContext;
using Perm = MedicalTrading.Contracts.Security.Permissions;

namespace MedicalTrading.Tests.Sales;

/// <summary>Plan 13: "Save invoice", the Pending invoices tab and the reminders. The test clock starts on 2026-12-15 09:00 (UTC zone).</summary>
public sealed class PendingInvoiceTests : IDisposable
{
    private readonly SalesTestContext _t = new();
    private readonly TestStore _backup = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _t.Dispose();

    private PendingInvoiceAlerts Alerts() => new(_t.Db, _t.Inv.Notifications, _backup, new InventoryClock(_t.Db, _t.Clock));

    private Task SavePendingAsync(DraftDto draft) => _t.Sales.SavePendingAsync(draft.Id, new SavePendingRequest(draft.Version), Ct);

    private async Task<DraftDto> PendingDraftAsync(long customer, long product, int quantity = 2)
    {
        var draft = await _t.DraftAsync(customer, [Line(product, quantity)], [Cash(100)]);
        await SavePendingAsync(draft);
        return draft;
    }

    private Task<List<Notification>> OpenAsync(NotificationType type) =>
        _t.Db.Notifications.AsNoTracking().Where(n => n.Type == type && n.ClosedAtUtc == null).ToListAsync(Ct);

    [Fact]
    public async Task A_saved_invoice_waits_in_pending_with_no_stock_debt_cash_or_sales_effect()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, batch) = await _t.StockedProductAsync(price: 100m, quantity: 10);

        var draft = await PendingDraftAsync(customer, product);

        Assert.Empty(await _t.Sales.GetDraftsAsync(false, Ct)); // it left the POS tabs
        var pending = Assert.Single(await _t.Sales.GetPendingAsync(Ct));
        Assert.Equal((draft.Id, "صيدلية الشفاء", 1, 200m), (pending.Id, pending.CustomerName, pending.LineCount, pending.NetSdg));
        Assert.Equal(_t.Clock.UtcNow, pending.SavedAtUtc);

        Assert.Equal(10, (await _t.Db.StockBatches.AsNoTracking().SingleAsync(b => b.Id == batch, Ct)).QuantityOnHand);
        Assert.Equal(0m, (await _t.Db.Customers.AsNoTracking().SingleAsync(c => c.Id == customer, Ct)).BalanceSdg);
        Assert.Equal(0m, (await _t.Db.CashBoxes.AsNoTracking().SingleAsync(b => b.Id == CashBox.MainId, Ct)).Balance);
        Assert.Empty(await _t.Db.SalesInvoices.ToListAsync(Ct));
        Assert.Empty(await _t.Db.TreasuryMovements.Where(m => m.Type != TreasuryMovementType.OpeningBalance).ToListAsync(Ct));

        // It cannot be changed or confirmed in place: it has to be opened from the Pending tab first.
        var saved = await _t.Sales.GetDraftAsync(draft.Id, Ct);
        await Assert.ThrowsAsync<BusinessRuleException>(() => _t.Sales.SaveDraftAsync(draft.Id,
            new SaveDraftRequest(customer, DiscountTypeDto.None, 0, null, [Line(product, 3)], [], saved.Version), Ct));
        await Assert.ThrowsAsync<BusinessRuleException>(() => _t.Sales.ConfirmAsync(draft.Id, new ConfirmDraftRequest(saved.Version), Ct));
    }

    [Fact]
    public async Task Saving_needs_a_customer_and_an_item()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, _) = await _t.StockedProductAsync();

        var noCustomer = await _t.DraftAsync(null, [Line(product, 1)]);
        var noItems = await _t.DraftAsync(customer, []);

        Assert.Contains("Customer", (await Assert.ThrowsAsync<ValidationException>(() => SavePendingAsync(noCustomer))).Errors.Keys);
        Assert.Contains("Lines", (await Assert.ThrowsAsync<ValidationException>(() => SavePendingAsync(noItems))).Errors.Keys);
        Assert.Empty(await _t.Sales.GetPendingAsync(Ct));
    }

    [Fact]
    public async Task Any_pos_user_takes_a_pending_invoice_once_and_confirms_it_at_the_rate_of_that_moment()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, batch) = await _t.StockedProductAsync(price: 100m, quantity: 10);
        var draft = await PendingDraftAsync(customer, product); // saved by the administrator (user 1)

        // Next day the rate is 600; the cashier (user 2) reviews the list.
        _t.Clock.UtcNow = _t.Clock.UtcNow.AddDays(1);
        _t.Db.ExchangeRates.Add(new ExchangeRate { SdgPerUsd = 600m, EffectiveFromUtc = _t.Clock.UtcNow.AddHours(-1) });
        await _t.Db.SaveChangesAsync(Ct);
        _t.UseCashier();
        Assert.Equal(draft.Id, Assert.Single(await _t.Sales.GetPendingAsync(Ct)).Id);

        var taken = await _t.Sales.TakePendingAsync(draft.Id, Ct);

        Assert.Equal(2, taken.OwnerUserId);
        Assert.Empty(await _t.Sales.GetPendingAsync(Ct));
        Assert.Equal(draft.Id, Assert.Single(await _t.Sales.GetDraftsAsync(false, Ct)).Id); // now one of the cashier's tabs
        await Assert.ThrowsAsync<ConflictException>(() => _t.Sales.TakePendingAsync(draft.Id, Ct)); // a second click / second PC

        var invoice = await _t.Sales.ConfirmAsync(draft.Id, new ConfirmDraftRequest(taken.Version), Ct);

        Assert.Equal(600m, invoice.ExchangeRate);
        Assert.Equal(8, (await _t.Db.StockBatches.AsNoTracking().SingleAsync(b => b.Id == batch, Ct)).QuantityOnHand);
    }

    [Fact]
    public async Task Any_pos_user_may_delete_a_pending_invoice_but_not_another_users_open_tab()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, _) = await _t.StockedProductAsync();
        var pending = await PendingDraftAsync(customer, product);
        var open = await _t.DraftAsync(customer, [Line(product, 1)]); // the administrator's open tab

        _t.UseCashier();
        await Assert.ThrowsAsync<ForbiddenException>(() => _t.Sales.DeleteDraftAsync(open.Id, Ct));
        await _t.Sales.DeleteDraftAsync(pending.Id, Ct);

        Assert.Empty(await _t.Sales.GetPendingAsync(Ct));
        Assert.False(await _t.Db.PosDrafts.AnyAsync(d => d.Id == pending.Id, Ct));
    }

    [Fact]
    public async Task Two_hours_before_the_backup_time_pos_users_are_reminded_once()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, _) = await _t.StockedProductAsync(quantity: 20);
        await PendingDraftAsync(customer, product);
        await PendingDraftAsync(customer, product);
        var alerts = Alerts();

        await alerts.RunAsync(Ct); // 09:00: too early
        Assert.Empty(await OpenAsync(NotificationType.PendingInvoicesBeforeClosing));
        Assert.Equal(new DateTime(2026, 12, 15, 18, 0, 0, DateTimeKind.Utc), alerts.NextReminderUtc(_t.Clock.UtcNow)); // backup 20:00 − 2 h

        _t.Clock.UtcNow = new DateTime(2026, 12, 15, 18, 5, 0, DateTimeKind.Utc);
        await alerts.RunAsync(Ct);
        await alerts.RunAsync(Ct); // once

        var reminder = Assert.Single(await OpenAsync(NotificationType.PendingInvoicesBeforeClosing));
        Assert.Equal((Perm.Sales.Pos, PendingInvoiceAlerts.EntityType), (reminder.RequiredPermission, reminder.EntityType));
        Assert.Contains("\"count\":\"2\"", reminder.ValuesJson, StringComparison.Ordinal);

        // A changed backup time moves the reminder (22:00 → 20:00 the next day).
        _backup.SaveSettings(BackupSettings.Default with { DailyTime = new TimeOnly(22, 0) });
        Assert.Equal(new DateTime(2026, 12, 15, 20, 0, 0, DateTimeKind.Utc), alerts.NextReminderUtc(_t.Clock.UtcNow));
    }

    [Fact]
    public async Task Nothing_pending_means_no_reminder_and_the_reminder_closes_when_the_last_one_is_handled()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, _) = await _t.StockedProductAsync();
        _t.Clock.UtcNow = new DateTime(2026, 12, 15, 18, 30, 0, DateTimeKind.Utc);

        await Alerts().RunAsync(Ct);
        Assert.Empty(await _t.Db.Notifications.ToListAsync(Ct));

        var draft = await PendingDraftAsync(customer, product);
        await Alerts().RunAsync(Ct);
        Assert.Single(await OpenAsync(NotificationType.PendingInvoicesBeforeClosing));

        await _t.Sales.TakePendingAsync(draft.Id, Ct);
        Assert.Empty(await OpenAsync(NotificationType.PendingInvoicesBeforeClosing));
    }

    [Fact]
    public async Task Next_day_pos_users_hear_about_yesterdays_pending_invoices_once()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, _) = await _t.StockedProductAsync(quantity: 20);
        var yesterdays = await PendingDraftAsync(customer, product);
        _t.Clock.UtcNow = new DateTime(2026, 12, 15, 18, 30, 0, DateTimeKind.Utc);
        await Alerts().RunAsync(Ct); // the evening reminder

        _t.Clock.UtcNow = new DateTime(2026, 12, 16, 8, 0, 0, DateTimeKind.Utc);
        var todays = await PendingDraftAsync(customer, product);
        await Alerts().RunAsync(Ct);
        await Alerts().RunAsync(Ct);

        var message = Assert.Single(await OpenAsync(NotificationType.PendingInvoicesFromYesterday));
        Assert.Contains("\"count\":\"1\"", message.ValuesJson, StringComparison.Ordinal); // only the one from before today
        Assert.Contains("\"older\":\"0\"", message.ValuesJson, StringComparison.Ordinal);
        Assert.Empty(await OpenAsync(NotificationType.PendingInvoicesBeforeClosing)); // replaced by this morning's message

        // Handling yesterday's invoice closes the message; today's pending one does not keep it open.
        await _t.Sales.DeleteDraftAsync(yesterdays.Id, Ct);
        Assert.Empty(await OpenAsync(NotificationType.PendingInvoicesFromYesterday));
        Assert.Equal(todays.Id, Assert.Single(await _t.Sales.GetPendingAsync(Ct)).Id);
    }

    [Fact]
    public async Task Invoices_older_than_yesterday_are_marked_in_the_morning_message()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, _) = await _t.StockedProductAsync();
        await PendingDraftAsync(customer, product);

        _t.Clock.UtcNow = _t.Clock.UtcNow.AddDays(3);
        await Alerts().RunAsync(Ct);

        Assert.Contains("\"older\":\"1\"", Assert.Single(await OpenAsync(NotificationType.PendingInvoicesFromYesterday)).ValuesJson,
            StringComparison.Ordinal);
    }

    private sealed class TestStore : IBackupStore
    {
        private BackupSettings _settings = BackupSettings.Default;
        public BackupSettings LoadSettings() => _settings;
        public void SaveSettings(BackupSettings settings) => _settings = settings;
        public void AppendLog(BackupLogEntryDto entry) { }
        public IReadOnlyList<BackupLogEntryDto> ReadLog(int max) => [];
        public DateTime? LoadSessionEpoch() => null;
        public void SaveSessionEpoch(DateTime utc) { }
    }
}
