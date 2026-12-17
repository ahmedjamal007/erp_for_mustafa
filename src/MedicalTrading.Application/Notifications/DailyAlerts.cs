using System.Globalization;
using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Inventory;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Domain.Inventory;
using MedicalTrading.Domain.Notifications;
using MedicalTrading.Domain.Suppliers;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Notifications;

public interface IDailyAlerts
{
    /// <summary>Creates today's stock and exchange-rate alerts when needed (once per day; plan 07 §2).</summary>
    Task RunAsync(CancellationToken cancellationToken);

    /// <summary>Deletes notifications older than <see cref="DailyAlerts.KeepDays"/> days, except open approvals (plan 07 N6).</summary>
    Task<int> PurgeAsync(CancellationToken cancellationToken);
}

internal sealed class DailyAlerts(IApplicationDbContext db, INotificationSink sink, InventoryClock clock) : IDailyAlerts
{
    public const int KeepDays = 180;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var today = clock.Today;
        var day = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        // Low stock: one alert per day; yesterday's is replaced.
        var lowKey = $"LowStock:{day}";
        if (!await sink.ExistsAsync(lowKey, cancellationToken))
        {
            await sink.CloseTypeAsync(NotificationType.LowStock, null, cancellationToken);
            var low = await db.Products.Where(p => p.IsActive && p.MinStockQty > 0)
                .CountAsync(p => (p.Batches.Sum(b => (int?)b.QuantityOnHand) ?? 0) <= p.MinStockQty, cancellationToken);
            if (low > 0)
                sink.NotifyPermission(NotificationType.LowStock, NotificationSeverity.Warning, Permissions.Inventory.View,
                    new Dictionary<string, string> { ["count"] = low.ToString(CultureInfo.InvariantCulture) }, dedupKey: lowKey);
        }

        // Expired / expiring batches (only batches that still have stock; "no expiry" batches never count).
        var expiryKey = $"ExpiringStock:{day}";
        if (!await sink.ExistsAsync(expiryKey, cancellationToken))
        {
            await sink.CloseTypeAsync(NotificationType.ExpiringStock, null, cancellationToken);
            var days = await clock.ExpiryWarningDaysAsync(cancellationToken);
            var limit = today.AddDays(days);
            var expired = await db.StockBatches.CountAsync(b => b.QuantityOnHand > 0 && b.ExpiryDate < today, cancellationToken);
            var soon = await db.StockBatches.CountAsync(b => b.QuantityOnHand > 0 && b.ExpiryDate >= today && b.ExpiryDate <= limit, cancellationToken);
            if (expired + soon > 0)
                sink.NotifyPermission(NotificationType.ExpiringStock, expired > 0 ? NotificationSeverity.Critical : NotificationSeverity.Warning,
                    Permissions.Inventory.View,
                    new Dictionary<string, string>
                    {
                        ["expired"] = expired.ToString(CultureInfo.InvariantCulture),
                        ["soon"] = soon.ToString(CultureInfo.InvariantCulture),
                        ["days"] = days.ToString(CultureInfo.InvariantCulture),
                    },
                    dedupKey: expiryKey);
        }

        // Today's exchange rate (closed by ExchangeRateService when a rate is set).
        var rateKey = $"ExchangeRateNotSet:{day}";
        var todayStartUtc = clock.DayStartUtc(today);
        if (!await sink.ExistsAsync(rateKey, cancellationToken)
            && !await db.ExchangeRates.AnyAsync(r => r.EffectiveFromUtc >= todayStartUtc, cancellationToken))
        {
            await sink.CloseTypeAsync(NotificationType.ExchangeRateNotSet, null, cancellationToken);
            sink.NotifyPermission(NotificationType.ExchangeRateNotSet, NotificationSeverity.Warning, Permissions.Rates.Manage,
                new Dictionary<string, string> { ["date"] = day }, dedupKey: rateKey);
        }

        // Supplier invoices due within the reminder days or overdue (plan 11 §7): one summary a day for those who pay suppliers.
        var dueKey = $"SupplierDue:{day}";
        if (!await sink.ExistsAsync(dueKey, cancellationToken))
        {
            await sink.CloseTypeAsync(NotificationType.SupplierInvoicesDue, null, cancellationToken);
            var reminderDays = await db.SupplierSettings.Select(s => (int?)s.DueReminderDays).FirstOrDefaultAsync(cancellationToken)
                ?? SupplierSettings.DefaultDueReminderDays;
            var limit = today.AddDays(reminderDays);
            var due = await db.PurchaseInvoices.Where(i => i.Status == PurchaseInvoiceStatus.Posted && i.Paid < i.Total && i.DueDate <= limit)
                .Select(i => new { i.SupplierId, Overdue = i.DueDate < today }).ToListAsync(cancellationToken);
            if (due.Count > 0)
            {
                var overdue = due.Count(d => d.Overdue);
                sink.NotifyPermission(NotificationType.SupplierInvoicesDue, overdue > 0 ? NotificationSeverity.Critical : NotificationSeverity.Warning,
                    Permissions.Suppliers.Pay,
                    new Dictionary<string, string>
                    {
                        ["overdue"] = overdue.ToString(CultureInfo.InvariantCulture),
                        ["soon"] = (due.Count - overdue).ToString(CultureInfo.InvariantCulture),
                        ["suppliers"] = due.Select(d => d.SupplierId).Distinct().Count().ToString(CultureInfo.InvariantCulture),
                        ["days"] = reminderDays.ToString(CultureInfo.InvariantCulture),
                    },
                    dedupKey: dueKey);
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<int> PurgeAsync(CancellationToken cancellationToken)
    {
        var cutoff = clock.UtcNow.AddDays(-KeepDays);
        var old = await db.Notifications
            .Where(n => n.CreatedAtUtc < cutoff && (n.ClosedAtUtc != null || !NotificationService.ApprovalTypes.Contains(n.Type)))
            .ToListAsync(cancellationToken);
        if (old.Count == 0) return 0;
        var ids = old.Select(n => n.Id).ToList();
        db.NotificationReads.RemoveRange(await db.NotificationReads.Where(r => ids.Contains(r.NotificationId)).ToListAsync(cancellationToken));
        db.Notifications.RemoveRange(old);
        await db.SaveChangesAsync(cancellationToken);
        return old.Count;
    }
}
