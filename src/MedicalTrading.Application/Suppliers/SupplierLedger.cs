using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Domain.Suppliers;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Suppliers;

/// <param name="CreditSdg">We owe more (an invoice).</param>
/// <param name="DebitSdg">We owe less (a payment, a cancellation). Exactly one of the two is above zero.</param>
public sealed record SupplierPosting(
    long SupplierId, SupplierEntryType EntryType, long SourceId, string DocumentNumber, DateTime EntryDateUtc,
    decimal DebitSdg, decimal CreditSdg, decimal UsdAmount, decimal ExchangeRate, string? Description);

/// <summary>The only way a supplier balance changes (plan 11 §2), inside the caller's transaction, saved with its SaveChanges.</summary>
public interface ISupplierLedger
{
    Task PostAsync(SupplierPosting posting, CancellationToken cancellationToken);
}

internal sealed class SupplierLedger(IApplicationDbContext db, IDbLocks locks, ICurrentUser user, TimeProvider clock) : ISupplierLedger
{
    public async Task PostAsync(SupplierPosting posting, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(posting);
        if (posting.DebitSdg < 0 || posting.CreditSdg < 0 || (posting.DebitSdg > 0) == (posting.CreditSdg > 0))
            throw new ArgumentException("Exactly one of debit / credit must be above zero.", nameof(posting));

        await locks.LockSuppliersAsync([posting.SupplierId], cancellationToken);
        var supplier = db.Suppliers.Local.FirstOrDefault(s => s.Id == posting.SupplierId)
            ?? await db.Suppliers.FirstOrDefaultAsync(s => s.Id == posting.SupplierId, cancellationToken)
            ?? throw new NotFoundException("Supplier", posting.SupplierId);
        // Start from the balance as it is now under the lock (the row may have been read earlier by this context), unless this same
        // operation already posted for the supplier and has not saved yet.
        if (!db.SupplierLedgerEntries.Local.Any(e => e.SupplierId == supplier.Id && e.Id == 0))
            supplier.BalanceSdg = await db.Suppliers.AsNoTracking().Where(s => s.Id == supplier.Id).Select(s => s.BalanceSdg).FirstAsync(cancellationToken);
        supplier.BalanceSdg += posting.CreditSdg - posting.DebitSdg;

        db.SupplierLedgerEntries.Add(new SupplierLedgerEntry
        {
            SupplierId = supplier.Id,
            EntryType = posting.EntryType,
            SourceId = posting.SourceId,
            DocumentNumber = posting.DocumentNumber,
            EntryDateUtc = posting.EntryDateUtc,
            DebitSdg = posting.DebitSdg,
            CreditSdg = posting.CreditSdg,
            UsdAmount = posting.UsdAmount,
            ExchangeRate = posting.ExchangeRate,
            Description = posting.Description is { Length: > SupplierLedgerEntry.DescriptionMaxLength } d
                ? d[..SupplierLedgerEntry.DescriptionMaxLength] : posting.Description,
            BalanceAfterSdg = supplier.BalanceSdg,
            CreatedAtUtc = clock.GetUtcNow().UtcDateTime,
            CreatedByUserId = user.UserId,
        });
    }
}
