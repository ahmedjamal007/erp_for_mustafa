using System.Globalization;
using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Backup;
using MedicalTrading.Application.Inventory;
using MedicalTrading.Application.Notifications;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Domain.Notifications;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Sales;

/// <summary>The reminders about pending invoices (plan 13), for everyone who may use the POS.</summary>
public interface IPendingInvoiceAlerts
{
    /// <summary>
    /// Sends what is due and closes what is done: the "before closing" reminder from 2 hours before the backup time until the backup,
    /// and once a day the "from yesterday" message. Safe to run as often as wanted.
    /// </summary>
    Task RunAsync(CancellationToken cancellationToken);

    /// <summary>When the next "before closing" reminder is due (UTC), so the scheduler can wake for it.</summary>
    DateTime NextReminderUtc(DateTime nowUtc);
}

internal sealed class PendingInvoiceAlerts(IApplicationDbContext db, INotificationSink sink, IBackupStore backups, InventoryClock clock)
    : IPendingInvoiceAlerts
{
    /// <summary>The backup time is taken as closing time; the reminder comes this long before it.</summary>
    public static readonly TimeSpan Ahead = TimeSpan.FromHours(2);

    /// <summary>What clicking the notifications opens (the Pending invoices tab).</summary>
    public const string EntityType = "PendingInvoices";

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var today = clock.Today;
        var todayStart = clock.DayStartUtc(today);
        var pending = await db.PosDrafts.AsNoTracking().Where(d => d.PendingAtUtc != null && d.ConfirmedInvoiceId == null)
            .Select(d => d.PendingAtUtc!.Value).ToListAsync(cancellationToken);
        var older = pending.Where(p => p < todayStart).ToList();

        await CloseDoneAsync(db, sink, todayStart, cancellationToken);

        // The first run of a new day: what was left from before today. Yesterday's evening reminder is replaced by it.
        var dayKey = "PendingFromYesterday:" + today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (older.Count > 0 && !await sink.ExistsAsync(dayKey, cancellationToken))
        {
            await sink.CloseTypeAsync(NotificationType.PendingInvoicesFromYesterday, null, cancellationToken);
            await sink.CloseTypeAsync(NotificationType.PendingInvoicesBeforeClosing, null, cancellationToken);
            var yesterdayStart = clock.DayStartUtc(today.AddDays(-1));
            sink.NotifyPermission(NotificationType.PendingInvoicesFromYesterday, NotificationSeverity.Warning, Permissions.Sales.Pos,
                new Dictionary<string, string>
                {
                    ["count"] = older.Count.ToString(CultureInfo.InvariantCulture),
                    ["older"] = older.Any(p => p < yesterdayStart) ? "1" : "0",
                },
                EntityType, dedupKey: dayKey);
        }

        // Before closing: from (backup time − 2 h) until the backup time, once per closing.
        if (pending.Count > 0 && ClosingWindow(now) is { } closingDay)
        {
            var key = "PendingBeforeClosing:" + closingDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (!await sink.ExistsAsync(key, cancellationToken))
            {
                await sink.CloseTypeAsync(NotificationType.PendingInvoicesBeforeClosing, null, cancellationToken);
                sink.NotifyPermission(NotificationType.PendingInvoicesBeforeClosing, NotificationSeverity.Warning, Permissions.Sales.Pos,
                    new Dictionary<string, string> { ["count"] = pending.Count.ToString(CultureInfo.InvariantCulture) }, EntityType, dedupKey: key);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public DateTime NextReminderUtc(DateTime nowUtc)
    {
        var today = clock.Today;
        return new[] { today, today.AddDays(1), today.AddDays(2) }.Select(d => ClosingUtc(d) - Ahead).Where(r => r > nowUtc).Min();
    }

    /// <summary>
    /// Closes the reminders whose cause is gone: both when nothing is pending, "from yesterday" when only today's are left.
    /// Also called by the POS after a pending invoice is confirmed, taken back or deleted, so the bell is right at once.
    /// </summary>
    internal static async Task CloseDoneAsync(IApplicationDbContext db, INotificationSink sink, DateTime todayStartUtc, CancellationToken cancellationToken)
    {
        var pending = db.PosDrafts.Where(d => d.PendingAtUtc != null && d.ConfirmedInvoiceId == null);
        if (!await pending.AnyAsync(cancellationToken))
        {
            await sink.CloseTypeAsync(NotificationType.PendingInvoicesBeforeClosing, null, cancellationToken);
            await sink.CloseTypeAsync(NotificationType.PendingInvoicesFromYesterday, null, cancellationToken);
        }
        else if (!await pending.AnyAsync(d => d.PendingAtUtc < todayStartUtc, cancellationToken))
        {
            await sink.CloseTypeAsync(NotificationType.PendingInvoicesFromYesterday, null, cancellationToken);
        }
    }

    /// <summary>The day whose closing (backup) time is less than 2 hours away, or null.</summary>
    private DateOnly? ClosingWindow(DateTime nowUtc)
    {
        var today = clock.Today;
        foreach (var day in new[] { today.AddDays(-1), today, today.AddDays(1) })
        {
            var closing = ClosingUtc(day);
            if (nowUtc >= closing - Ahead && nowUtc < closing) return day;
        }
        return null;
    }

    /// <summary>The backup time of that local day, in UTC. The backup time always has a value (default 20:00), plan 13 Q5.</summary>
    private DateTime ClosingUtc(DateOnly day) => clock.DayStartUtc(day) + backups.LoadSettings().DailyTime.ToTimeSpan();
}
