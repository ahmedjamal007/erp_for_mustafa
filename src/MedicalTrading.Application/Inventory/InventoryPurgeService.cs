using System.Text.Json;
using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Backup;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Domain.Auditing;
using MedicalTrading.Domain.Common;
using MedicalTrading.Domain.Inventory;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Inventory;

public interface IInventoryPurgeService
{
    /// <summary>Deletes the products with all their batches, movements, receipt / adjustment lines and price history.</summary>
    Task<PurgeResultDto> DeleteProductsAsync(DeleteProductsRequest request, CancellationToken cancellationToken = default);

    /// <summary>Deletes every product, category and stock document; numbering restarts at P000001 / SR-000001 / ADJ-000001.</summary>
    Task<PurgeResultDto> ResetAsync(ResetInventoryRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// Clearing test data (client, 2026-12-15; plan 06 §9 I22). Destructive, so: Administrator role only, typed confirmation,
/// and a successful backup from the last <see cref="BackupWindow"/> (the data can be restored), all in one transaction, audited.
/// </summary>
internal sealed class InventoryPurgeService(
    IApplicationDbContext db,
    IDbLocks locks,
    IPermissionChecker permissions,
    ICurrentUser user,
    IRecentBackupCheck backups,
    TimeProvider clock,
    Notifications.INotificationSink? notifications = null) : IInventoryPurgeService
{
    public static readonly TimeSpan BackupWindow = TimeSpan.FromMinutes(15);

    public async Task<PurgeResultDto> DeleteProductsAsync(DeleteProductsRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var ids = (request.ProductIds ?? []).Distinct().ToList();
        if (ids.Count == 0)
            throw new ValidationException(nameof(request.ProductIds), "Select the products to delete.");
        await CheckAsync(request.Confirmation, cancellationToken);

        await using var transaction = await locks.BeginAsync(cancellationToken);
        await locks.LockProductsAsync(ids, cancellationToken);
        var products = await db.Products.Where(p => ids.Contains(p.Id)).ToListAsync(cancellationToken);
        if (products.Count != ids.Count)
            throw new NotFoundException("Product", string.Join(", ", ids.Except(products.Select(p => p.Id))));

        var result = await RemoveAsync(ids, products, cancellationToken);
        Audit("Inventory.DeleteProducts", result, [.. products.Select(p => p.Code)]);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return result;
    }

    public async Task<PurgeResultDto> ResetAsync(ResetInventoryRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await CheckAsync(request.Confirmation, cancellationToken);

        await using var transaction = await locks.BeginAsync(cancellationToken);
        var ids = await db.Products.Select(p => p.Id).ToListAsync(cancellationToken);
        await locks.LockProductsAsync(ids, cancellationToken);
        var products = await db.Products.ToListAsync(cancellationToken);
        var result = await RemoveAsync(ids, products, cancellationToken);

        // Documents without lines (none expected) and categories go too; numbering starts again.
        db.StockReceipts.RemoveRange(await db.StockReceipts.Where(r => !r.Lines.Any()).ToListAsync(cancellationToken));
        db.StockAdjustments.RemoveRange(await db.StockAdjustments.Where(a => !a.Lines.Any()).ToListAsync(cancellationToken));
        var categories = await db.ProductCategories.ToListAsync(cancellationToken);
        db.ProductCategories.RemoveRange(categories);
        string[] sequences = [NumberSequence.Product, NumberSequence.StockReceipt, NumberSequence.StockAdjustment];
        foreach (var name in sequences)
            await locks.LockSequenceAsync(name, cancellationToken);
        foreach (var sequence in await db.NumberSequences.Where(s => sequences.Contains(s.Name)).ToListAsync(cancellationToken))
            sequence.NextValue = 1;

        result = result with { Categories = categories.Count };
        Audit("Inventory.Reset", result, []);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return result;
    }

    private async Task CheckAsync(string? confirmation, CancellationToken cancellationToken)
    {
        if (!await permissions.IsAdministratorAsync(cancellationToken))
            throw new ForbiddenException("Only an administrator can delete inventory data.");
        if (!DeleteConfirmation.Matches(confirmation))
            throw new ValidationException("Confirmation", $"Type {DeleteConfirmation.English} or {DeleteConfirmation.Arabic} to confirm.");
        if (!backups.HasRecentSuccessfulBackup(BackupWindow))
            throw new BusinessRuleException(
                $"Make a backup first (Settings → Backup → Backup Now). Deleting needs a successful backup from the last {BackupWindow.TotalMinutes:0} minutes, " +
                "so the data can be restored if something was deleted by mistake.");
    }

    /// <summary>Removes the products and everything that refers to them (one SaveChanges: EF orders the deletes).</summary>
    private async Task<PurgeResultDto> RemoveAsync(List<long> ids, List<Product> products, CancellationToken cancellationToken)
    {
        // Plan 10: sold products stay — invoices are permanent records (stock, customer accounts and the cash box refer to them).
        var sold = await db.SalesInvoiceLines.Where(l => ids.Contains(l.ProductId)).Select(l => l.ProductCode).Distinct().Take(10)
            .ToListAsync(cancellationToken);
        if (sold.Count > 0)
            throw new BusinessRuleException($"These products appear on sales invoices and cannot be deleted: {string.Join(", ", sold)}. " +
                "Disable them instead.");
        // Plan 11: so do bought ones (supplier accounts refer to the purchase invoices).
        var bought = await (from l in db.PurchaseInvoiceLines
                            where ids.Contains(l.ProductId)
                            join p in db.Products on l.ProductId equals p.Id
                            select p.Code).Distinct().Take(10).ToListAsync(cancellationToken);
        if (bought.Count > 0)
            throw new BusinessRuleException($"These products appear on purchase invoices and cannot be deleted: {string.Join(", ", bought)}. " +
                "Disable them instead.");
        var movements = await db.StockMovements.Where(m => ids.Contains(m.ProductId)).ToListAsync(cancellationToken);
        var receipts = await db.StockReceipts.Include(r => r.Lines).Where(r => r.Lines.Any(l => ids.Contains(l.ProductId))).ToListAsync(cancellationToken);
        var adjustments = await db.StockAdjustments.Include(a => a.Lines).Where(a => a.Lines.Any(l => ids.Contains(l.ProductId))).ToListAsync(cancellationToken);
        var prices = await db.ProductPriceChanges.Where(c => ids.Contains(c.ProductId)).ToListAsync(cancellationToken);
        var batches = await db.StockBatches.Where(b => ids.Contains(b.ProductId)).ToListAsync(cancellationToken);

        db.StockMovements.RemoveRange(movements);
        var receiptsDeleted = 0;
        foreach (var receipt in receipts)
        {
            var lines = receipt.Lines.Where(l => ids.Contains(l.ProductId)).ToList();
            db.StockReceiptLines.RemoveRange(lines);
            if (lines.Count == receipt.Lines.Count) { db.StockReceipts.Remove(receipt); receiptsDeleted++; }
        }
        var adjustmentsDeleted = 0;
        foreach (var adjustment in adjustments)
        {
            var lines = adjustment.Lines.Where(l => ids.Contains(l.ProductId)).ToList();
            db.StockAdjustmentLines.RemoveRange(lines);
            if (lines.Count == adjustment.Lines.Count)
            {
                db.StockAdjustments.Remove(adjustment);
                adjustmentsDeleted++;
                // Nothing is left to approve.
                if (notifications is not null)
                    await notifications.CloseForEntityAsync(Domain.Notifications.NotificationType.AdjustmentPendingApproval,
                        nameof(StockAdjustment), adjustment.Id, "Deleted", cancellationToken);
            }
        }
        db.ProductPriceChanges.RemoveRange(prices);
        db.StockBatches.RemoveRange(batches);
        db.Products.RemoveRange(products);
        return new PurgeResultDto(products.Count, batches.Count, receiptsDeleted, adjustmentsDeleted, movements.Count, 0);
    }

    private void Audit(string action, PurgeResultDto result, string[] codes) =>
        db.AuditLogs.Add(new AuditLog
        {
            TimestampUtc = clock.GetUtcNow().UtcDateTime,
            UserId = user.UserId,
            UserName = user.UserName,
            Action = AuditAction.SensitiveOperation,
            EntityType = action,
            Changes = JsonSerializer.Serialize(new { result, products = codes }),
            ClientMachine = user.ClientMachine,
            ClientIp = user.ClientIp,
        });
}
