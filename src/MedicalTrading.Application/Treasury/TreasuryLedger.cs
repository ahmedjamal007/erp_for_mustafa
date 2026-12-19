using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Domain.Treasury;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Treasury;

/// <param name="Amount">Positive = money in, negative = money out, in the account's currency.</param>
public sealed record TreasuryPosting(
    TreasuryAccountKind AccountKind, long AccountId, TreasuryMovementType Type, long SourceId, string DocumentNumber, Currency Currency,
    decimal Amount, string? Description);

/// <summary>
/// The only way a cash box or bank account balance changes (plan 10 §2): one movement row and the cached balance, under a row lock,
/// inside the caller's transaction (saved with the caller's SaveChanges). A document posts once per account.
/// </summary>
public interface ITreasuryLedger
{
    Task PostAsync(TreasuryPosting posting, CancellationToken cancellationToken);
}

internal sealed class TreasuryLedger(IApplicationDbContext db, IDbLocks locks, ICurrentUser user, TimeProvider clock) : ITreasuryLedger
{
    public async Task PostAsync(TreasuryPosting posting, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(posting);
        if (posting.Amount == 0) return;

        decimal balance;
        if (posting.AccountKind == TreasuryAccountKind.CashBox)
        {
            await locks.LockCashBoxesAsync([posting.AccountId], cancellationToken);
            var box = await db.CashBoxes.FirstOrDefaultAsync(b => b.Id == posting.AccountId, cancellationToken)
                ?? throw new NotFoundException("Cash box", posting.AccountId);
            if (box.Currency != posting.Currency)
                throw new BusinessRuleException($"The cash box {box.Name} holds {box.Currency} only, not {posting.Currency}.");
            box.Balance += posting.Amount;
            balance = box.Balance;
        }
        else
        {
            await locks.LockBankAccountsAsync([posting.AccountId], cancellationToken);
            var account = await db.BankAccounts.FirstOrDefaultAsync(a => a.Id == posting.AccountId, cancellationToken)
                ?? throw new NotFoundException("Bank account", posting.AccountId);
            if (account.Currency != posting.Currency)
                throw new BusinessRuleException($"The bank account {account.Display} is in {account.Currency}, not {posting.Currency}.");
            account.Balance += posting.Amount;
            balance = account.Balance;
        }

        db.TreasuryMovements.Add(new TreasuryMovement
        {
            AccountKind = posting.AccountKind,
            AccountId = posting.AccountId,
            Type = posting.Type,
            SourceId = posting.SourceId,
            DocumentNumber = posting.DocumentNumber,
            OccurredAtUtc = clock.GetUtcNow().UtcDateTime,
            Currency = posting.Currency,
            Amount = posting.Amount,
            BalanceAfter = balance,
            Description = posting.Description is { Length: > TreasuryMovement.DescriptionMaxLength } d
                ? d[..TreasuryMovement.DescriptionMaxLength] : posting.Description,
            UserId = user.UserId,
        });
    }
}
