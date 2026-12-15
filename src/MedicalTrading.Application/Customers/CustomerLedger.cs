using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Domain.Customers;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Customers;

/// <summary>A change of a customer's balance caused by one document (plan 04 §1).</summary>
/// <param name="DebitSdg">What the customer owes more (an invoice). Exactly one of debit / credit is above zero.</param>
/// <param name="CreditSdg">What the customer paid or got back (payment, cleared cheque, return).</param>
/// <param name="UsdAmount">The document's own USD value at its own <paramref name="ExchangeRate"/> (shown on the statement).</param>
public sealed record CustomerPosting(
    long CustomerId,
    CustomerEntryType EntryType,
    long SourceId,
    string DocumentNumber,
    DateTime EntryDateUtc,
    decimal DebitSdg,
    decimal CreditSdg,
    decimal UsdAmount,
    decimal ExchangeRate,
    string? Description);

/// <summary>
/// The only way a customer balance changes (plan 09 §3). Used by POS, debt payments and cheques inside their own transaction
/// (from <see cref="IDbLocks.BeginAsync"/>); saved with the caller's SaveChanges.
/// </summary>
public interface ICustomerLedger
{
    /// <returns>False when this document had already posted (repeating is harmless).</returns>
    Task<bool> PostAsync(CustomerPosting posting, CancellationToken cancellationToken);
}

internal sealed class CustomerLedger(IApplicationDbContext db, IDbLocks locks, ICurrentUser user, TimeProvider clock) : ICustomerLedger
{
    public async Task<bool> PostAsync(CustomerPosting posting, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(posting);
        if (posting.DebitSdg < 0 || posting.CreditSdg < 0 || (posting.DebitSdg > 0) == (posting.CreditSdg > 0))
            throw new ArgumentException("Exactly one of debit / credit must be above zero.", nameof(posting));

        // The customer row is locked first: two documents of the same customer post one after the other.
        await locks.LockCustomersAsync([posting.CustomerId], cancellationToken);

        if (db.CustomerLedgerEntries.Local.Any(e => e.EntryType == posting.EntryType && e.SourceId == posting.SourceId)
            || await db.CustomerLedgerEntries.AnyAsync(e => e.EntryType == posting.EntryType && e.SourceId == posting.SourceId, cancellationToken))
            return false;

        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == posting.CustomerId, cancellationToken)
            ?? throw new NotFoundException("Customer", posting.CustomerId);
        customer.BalanceSdg += posting.DebitSdg - posting.CreditSdg;

        db.CustomerLedgerEntries.Add(new CustomerLedgerEntry
        {
            CustomerId = customer.Id,
            EntryType = posting.EntryType,
            SourceId = posting.SourceId,
            DocumentNumber = posting.DocumentNumber,
            EntryDateUtc = posting.EntryDateUtc,
            DebitSdg = posting.DebitSdg,
            CreditSdg = posting.CreditSdg,
            UsdAmount = posting.UsdAmount,
            ExchangeRate = posting.ExchangeRate,
            Description = posting.Description is { Length: > CustomerLedgerEntry.DescriptionMaxLength } d
                ? d[..CustomerLedgerEntry.DescriptionMaxLength] : posting.Description,
            BalanceAfterSdg = customer.BalanceSdg,
            CreatedAtUtc = clock.GetUtcNow().UtcDateTime,
            CreatedByUserId = user.UserId,
        });
        return true;
    }
}
