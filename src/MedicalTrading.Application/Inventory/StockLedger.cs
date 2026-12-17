using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Domain.Common;
using MedicalTrading.Domain.Inventory;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Inventory;

/// <summary>A change of one batch, waiting for its document id (known once the document is saved).</summary>
internal sealed record PendingMovement(StockBatch Batch, int Quantity, decimal UnitCostSdg, StockMovementType Type, int BalanceAfter);

/// <summary>
/// The only place where batch quantities change (plan 06 §4). Callers run inside a transaction from
/// <see cref="IDbLocks.BeginAsync"/> and have locked the products involved with <see cref="IDbLocks.LockProductsAsync"/>.
/// POS and purchase invoices will use the same methods.
/// </summary>
internal sealed class StockLedger(IApplicationDbContext db, ICurrentUser user, TimeProvider clock)
{
    private const int CostDecimals = 4;

    /// <summary>The batch for product + batch number + expiry; created (empty) when it does not exist yet.</summary>
    public async Task<StockBatch> GetOrCreateBatchAsync(long productId, string batchNo, DateOnly expiry, CancellationToken cancellationToken)
    {
        // A batch added earlier in this same operation is not in the database yet.
        var batch = db.StockBatches.Local.FirstOrDefault(b => b.ProductId == productId && b.BatchNo == batchNo && b.ExpiryDate == expiry)
            ?? await db.StockBatches.FirstOrDefaultAsync(b => b.ProductId == productId && b.BatchNo == batchNo && b.ExpiryDate == expiry,
                cancellationToken);
        if (batch is not null)
            return batch;

        batch = new StockBatch
        {
            ProductId = productId,
            BatchNo = batchNo,
            ExpiryDate = expiry,
            FirstReceivedAtUtc = clock.GetUtcNow().UtcDateTime,
        };
        db.StockBatches.Add(batch);
        return batch;
    }

    /// <summary>Stock coming in at a buying price: the batch cost becomes the weighted average (plan 06 §2).</summary>
    public static PendingMovement Receive(StockBatch batch, int quantity, decimal unitCostSdg, StockMovementType type)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        var existing = Math.Max(batch.QuantityOnHand, 0);
        batch.UnitCostSdg = existing == 0
            ? unitCostSdg
            : decimal.Round((existing * batch.UnitCostSdg + quantity * unitCostSdg) / (existing + quantity), CostDecimals);
        batch.QuantityOnHand += quantity;
        return new PendingMovement(batch, quantity, unitCostSdg, type, batch.QuantityOnHand);
    }

    /// <summary>
    /// Takes back stock that came in at <paramref name="unitCostSdg"/> (a cancelled or edited purchase invoice): the batch cost
    /// returns to the average of what stays. The quantity can never go below zero.
    /// </summary>
    public static PendingMovement Unreceive(StockBatch batch, int quantity, decimal unitCostSdg, StockMovementType type, string productName)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        var before = batch.QuantityOnHand;
        var movement = Change(batch, -quantity, type, productName);
        var left = batch.QuantityOnHand;
        if (left > 0)
            batch.UnitCostSdg = Math.Max(0, decimal.Round((before * batch.UnitCostSdg - quantity * unitCostSdg) / left, CostDecimals));
        return movement with { UnitCostSdg = unitCostSdg };
    }

    /// <summary>Adds or removes stock at the batch's own cost. The quantity can never go below zero.</summary>
    public static PendingMovement Change(StockBatch batch, int change, StockMovementType type, string productName)
    {
        if (batch.QuantityOnHand + change < 0)
            throw new BusinessRuleException(
                $"Not enough stock of {productName} (batch {DisplayBatch(batch)}{(batch.HasExpiry ? $", expiry {batch.ExpiryDate:yyyy-MM-dd}" : "")}): " +
                $"available {batch.QuantityOnHand}, requested {-change}.");
        batch.QuantityOnHand += change;
        return new PendingMovement(batch, change, batch.UnitCostSdg, type, batch.QuantityOnHand);
    }

    /// <summary>Writes the movements once the source document has its id.</summary>
    public void Post(IEnumerable<PendingMovement> movements, string documentType, long documentId, string documentNumber)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var m in movements)
        {
            db.StockMovements.Add(new StockMovement
            {
                BatchId = m.Batch.Id,
                ProductId = m.Batch.ProductId,
                OccurredAtUtc = now,
                Type = m.Type,
                Quantity = m.Quantity,
                UnitCostSdg = m.UnitCostSdg,
                BatchBalanceAfter = m.BalanceAfter,
                DocumentType = documentType,
                DocumentId = documentId,
                DocumentNumber = documentNumber,
                UserId = user.UserId,
            });
        }
    }

    public static string DisplayBatch(StockBatch batch) => batch.BatchNo.Length == 0 ? "-" : batch.BatchNo;
}

/// <summary>Gap-free document numbers taken inside the document's transaction.</summary>
internal sealed class NumberSequences(IApplicationDbContext db, IDbLocks locks)
{
    public async Task<long> NextAsync(string name, CancellationToken cancellationToken)
    {
        await locks.LockSequenceAsync(name, cancellationToken);
        var sequence = db.NumberSequences.Local.FirstOrDefault(s => s.Name == name)
            ?? await db.NumberSequences.FirstOrDefaultAsync(s => s.Name == name, cancellationToken);
        if (sequence is null)
        {
            sequence = new NumberSequence { Name = name, NextValue = 1 };
            db.NumberSequences.Add(sequence);
        }
        return sequence.NextValue++;
    }

    public static string Format(string prefix, long value) =>
        prefix + "-" + value.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
}
