using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Treasury;
using MedicalTrading.Domain.Treasury;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Treasury;

public interface ITreasuryService
{
    Task<CashBoxDto> GetCashBoxAsync(CancellationToken cancellationToken = default);
    Task<PagedResult<TreasuryMovementDto>> GetCashBoxMovementsAsync(TreasuryMovementQuery query, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BankAccountDto>> GetBankAccountsAsync(bool includeInactive, CancellationToken cancellationToken = default);
    Task<BankAccountDto> SaveBankAccountAsync(long? id, SaveBankAccountRequest request, CancellationToken cancellationToken = default);
    Task<PagedResult<TreasuryMovementDto>> GetBankAccountMovementsAsync(long id, TreasuryMovementQuery query, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BankDto>> GetBanksAsync(bool includeInactive, CancellationToken cancellationToken = default);
    Task<BankDto> SaveBankAsync(long? id, SaveBankRequest request, CancellationToken cancellationToken = default);

    Task<PagedResult<IncomingChequeDto>> GetChequesAsync(ChequeQuery query, CancellationToken cancellationToken = default);
}

internal sealed class TreasuryService(IApplicationDbContext db, IDbLocks locks, ITreasuryLedger ledger, TimeProvider clock) : ITreasuryService
{
    public async Task<CashBoxDto> GetCashBoxAsync(CancellationToken cancellationToken = default)
    {
        var box = await db.CashBoxes.AsNoTracking().FirstOrDefaultAsync(b => b.Id == CashBox.MainId, cancellationToken)
            ?? throw new NotFoundException("Cash box", CashBox.MainId);
        return new CashBoxDto(box.Id, box.Name, box.BalanceSdg);
    }

    public Task<PagedResult<TreasuryMovementDto>> GetCashBoxMovementsAsync(TreasuryMovementQuery query, CancellationToken cancellationToken = default) =>
        MovementsAsync(TreasuryAccountKind.CashBox, CashBox.MainId, query, cancellationToken);

    // ------------------------------------------------------------ bank accounts

    public async Task<IReadOnlyList<BankAccountDto>> GetBankAccountsAsync(bool includeInactive, CancellationToken cancellationToken = default)
    {
        var accounts = await db.BankAccounts.AsNoTracking().Where(a => includeInactive || a.IsActive)
            .OrderBy(a => a.BankName).ThenBy(a => a.AccountNumber).ToListAsync(cancellationToken);
        var ids = accounts.Select(a => a.Id).ToList();
        var used = await db.TreasuryMovements.AsNoTracking()
            .Where(m => m.AccountKind == TreasuryAccountKind.BankAccount && ids.Contains(m.AccountId) && m.Type != TreasuryMovementType.OpeningBalance)
            .Select(m => m.AccountId).Distinct().ToListAsync(cancellationToken);
        return [.. accounts.Select(a => ToDto(a, used.Contains(a.Id)))];
    }

    public async Task<BankAccountDto> SaveBankAccountAsync(long? id, SaveBankAccountRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var errors = new Dictionary<string, string[]>();
        var bankName = Clean(request.BankName);
        var holder = Clean(request.AccountHolder);
        var number = Clean(request.AccountNumber);
        var branch = Clean(request.Branch);
        var notes = Clean(request.Notes);
        if (bankName is null || bankName.Length > BankAccount.BankNameMaxLength) errors["BankName"] = ["Enter the bank name."];
        if (holder is null || holder.Length > BankAccount.HolderMaxLength) errors["AccountHolder"] = ["Enter the account holder."];
        if (number is null || number.Length > BankAccount.NumberMaxLength) errors["AccountNumber"] = ["Enter the account number."];
        if (branch?.Length > BankAccount.BranchMaxLength) errors["Branch"] = ["The branch is too long."];
        if (notes?.Length > BankAccount.NotesMaxLength) errors["Notes"] = ["The notes are too long."];
        if (!Enum.IsDefined(request.Currency)) errors["Currency"] = ["Choose SDG or USD."];
        if (request.OpeningBalance < 0 || request.OpeningBalance >= 1_000_000_000_000m) errors["OpeningBalance"] = ["Enter an opening balance of 0 or more."];
        if (errors.Count > 0) throw new ValidationException(errors);
        if (await db.BankAccounts.AnyAsync(a => a.BankName == bankName && a.AccountNumber == number && a.Id != id, cancellationToken))
            throw new ConflictException($"The account {number} at {bankName} already exists.");

        await using var transaction = await locks.BeginAsync(cancellationToken);
        BankAccount account;
        var currency = (Currency)request.Currency;
        if (id is null)
        {
            account = new BankAccount
            {
                BankName = bankName!, AccountHolder = holder!, AccountNumber = number!, Branch = branch, Currency = currency,
                OpeningBalance = request.OpeningBalance, IsActive = request.IsActive, Notes = notes,
            };
            db.BankAccounts.Add(account);
            await db.SaveChangesAsync(cancellationToken);
            await ledger.PostAsync(new TreasuryPosting(TreasuryAccountKind.BankAccount, account.Id, TreasuryMovementType.OpeningBalance, account.Id,
                "OPENING", currency, request.OpeningBalance, "Opening balance"), cancellationToken);
        }
        else
        {
            account = await db.BankAccounts.FirstOrDefaultAsync(a => a.Id == id, cancellationToken) ?? throw new NotFoundException("Bank account", id);
            if (account.Version != request.Version)
                throw new ConflictException("This bank account was changed by another user. Reload and try again.");
            var used = await HasMovementsAsync(account.Id, cancellationToken);
            if (used && (currency != account.Currency || request.OpeningBalance != account.OpeningBalance))
                throw new BusinessRuleException("Money has already moved through this account: its currency and opening balance can no longer change.");
            account.BankName = bankName!;
            account.AccountHolder = holder!;
            account.AccountNumber = number!;
            account.Branch = branch;
            account.IsActive = request.IsActive;
            account.Notes = notes;
            if (!used && (currency != account.Currency || request.OpeningBalance != account.OpeningBalance))
            {
                // Before any real movement the opening balance can still be corrected: its movement is replaced.
                db.TreasuryMovements.RemoveRange(await db.TreasuryMovements.Where(m => m.AccountKind == TreasuryAccountKind.BankAccount
                    && m.AccountId == account.Id && m.Type == TreasuryMovementType.OpeningBalance).ToListAsync(cancellationToken));
                await db.SaveChangesAsync(cancellationToken);
                account.Currency = currency;
                account.OpeningBalance = request.OpeningBalance;
                account.Balance = 0;
                await ledger.PostAsync(new TreasuryPosting(TreasuryAccountKind.BankAccount, account.Id, TreasuryMovementType.OpeningBalance,
                    account.Id, "OPENING", currency, request.OpeningBalance, "Opening balance"), cancellationToken);
            }
        }
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return ToDto(account, await HasMovementsAsync(account.Id, cancellationToken));
    }

    public async Task<PagedResult<TreasuryMovementDto>> GetBankAccountMovementsAsync(long id, TreasuryMovementQuery query,
        CancellationToken cancellationToken = default)
    {
        if (!await db.BankAccounts.AnyAsync(a => a.Id == id, cancellationToken)) throw new NotFoundException("Bank account", id);
        return await MovementsAsync(TreasuryAccountKind.BankAccount, id, query, cancellationToken);
    }

    // ------------------------------------------------------------ banks (the customers' banks, for cheques)

    public async Task<IReadOnlyList<BankDto>> GetBanksAsync(bool includeInactive, CancellationToken cancellationToken = default) =>
        await db.Banks.AsNoTracking().Where(b => includeInactive || b.IsActive).OrderBy(b => b.NameAr)
            .Select(b => new BankDto(b.Id, b.NameAr, b.NameEn, b.IsActive, b.Version)).ToListAsync(cancellationToken);

    public async Task<BankDto> SaveBankAsync(long? id, SaveBankRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var nameAr = Clean(request.NameAr);
        var nameEn = Clean(request.NameEn);
        if (nameAr is null || nameAr.Length > Bank.NameMaxLength || nameEn?.Length > Bank.NameMaxLength)
            throw new ValidationException("NameAr", "Enter the bank name (at most 150 characters).");
        if (await db.Banks.AnyAsync(b => b.NameAr == nameAr && b.Id != id, cancellationToken))
            throw new ConflictException($"The bank {nameAr} already exists.");
        Bank bank;
        if (id is null)
        {
            bank = new Bank { NameAr = nameAr, NameEn = nameEn, IsActive = request.IsActive };
            db.Banks.Add(bank);
        }
        else
        {
            bank = await db.Banks.FirstOrDefaultAsync(b => b.Id == id, cancellationToken) ?? throw new NotFoundException("Bank", id);
            if (bank.Version != request.Version) throw new ConflictException("This bank was changed by another user. Reload and try again.");
            bank.NameAr = nameAr;
            bank.NameEn = nameEn;
            bank.IsActive = request.IsActive;
        }
        await db.SaveChangesAsync(cancellationToken);
        return new BankDto(bank.Id, bank.NameAr, bank.NameEn, bank.IsActive, bank.Version);
    }

    // ------------------------------------------------------------ incoming cheques

    public async Task<PagedResult<IncomingChequeDto>> GetChequesAsync(ChequeQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var cheques = from c in db.IncomingCheques.AsNoTracking()
                      join b in db.Banks on c.BankId equals b.Id
                      join cu in db.Customers on c.CustomerId equals cu.Id
                      join i in db.SalesInvoices on c.SalesInvoiceId equals (long?)i.Id into invoices
                      from i in invoices.DefaultIfEmpty()
                      join a in db.BankAccounts on c.DepositBankAccountId equals (long?)a.Id into accounts
                      from a in accounts.DefaultIfEmpty()
                      select new { c, BankName = b.NameAr, cu.Code, cu.Name, InvoiceNo = i != null ? i.InvoiceNo : null, Account = a };
        if (query.Status is { } status) cheques = cheques.Where(x => x.c.Status == (ChequeStatus)status);
        if (query.BankId is { } bankId) cheques = cheques.Where(x => x.c.BankId == bankId);
        if (query.From is { } from) cheques = cheques.Where(x => x.c.ChequeDate >= from);
        if (query.To is { } to) cheques = cheques.Where(x => x.c.ChequeDate <= to);
        if (Clean(query.Search) is { } s)
            cheques = cheques.Where(x => x.c.ChequeNo.Contains(s) || x.c.TransactionNo.Contains(s) || x.Name.Contains(s) || x.Code == s
                || (x.InvoiceNo != null && x.InvoiceNo.Contains(s)));
        var total = await cheques.CountAsync(cancellationToken);
        var rows = await cheques.OrderByDescending(x => x.c.ReceivedAtUtc).ThenByDescending(x => x.c.Id).Skip(query.Skip).Take(query.Take)
            .ToListAsync(cancellationToken);
        return new PagedResult<IncomingChequeDto>([.. rows.Select(x => new IncomingChequeDto(x.c.Id, x.c.BankId, x.BankName, x.c.ChequeNo,
            x.c.TransactionNo, (CurrencyDto)x.c.Currency, x.c.Amount, x.c.AmountSdg, x.c.AmountUsd, x.c.ChequeDate, x.c.CustomerId, x.Code, x.Name,
            x.c.SalesInvoiceId, x.InvoiceNo, x.Account?.Display, (ChequeStatusDto)x.c.Status, x.c.ReceivedAtUtc, x.c.Notes))],
            query.Page, query.Take, total);
    }

    // ------------------------------------------------------------ helpers

    private async Task<PagedResult<TreasuryMovementDto>> MovementsAsync(TreasuryAccountKind kind, long accountId, TreasuryMovementQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var movements = db.TreasuryMovements.AsNoTracking().Where(m => m.AccountKind == kind && m.AccountId == accountId);
        if (query.From is { } from) { var f = DayStartUtc(from); movements = movements.Where(m => m.OccurredAtUtc >= f); }
        if (query.To is { } to) { var t = DayStartUtc(to.AddDays(1)); movements = movements.Where(m => m.OccurredAtUtc < t); }
        if (Clean(query.Search) is { } s) movements = movements.Where(m => m.DocumentNumber.Contains(s) || (m.Description != null && m.Description.Contains(s)));
        var total = await movements.CountAsync(cancellationToken);
        var rows = await (from m in movements
                          join u in db.Users on m.UserId equals (long?)u.Id into users
                          from u in users.DefaultIfEmpty()
                          orderby m.OccurredAtUtc descending, m.Id descending
                          select new { m, UserName = u != null ? u.FullName : null })
            .Skip(query.Skip).Take(query.Take).ToListAsync(cancellationToken);
        return new PagedResult<TreasuryMovementDto>([.. rows.Select(x => new TreasuryMovementDto(x.m.Id, x.m.OccurredAtUtc,
            (TreasuryMovementTypeDto)x.m.Type, x.m.DocumentNumber, x.m.Description, (CurrencyDto)x.m.Currency, x.m.Amount, x.m.BalanceAfter,
            x.UserName))], query.Page, query.Take, total);
    }

    private Task<bool> HasMovementsAsync(long accountId, CancellationToken cancellationToken) =>
        db.TreasuryMovements.AnyAsync(m => m.AccountKind == TreasuryAccountKind.BankAccount && m.AccountId == accountId
            && m.Type != TreasuryMovementType.OpeningBalance, cancellationToken);

    private static BankAccountDto ToDto(BankAccount a, bool used) => new(a.Id, a.BankName, a.AccountHolder, a.AccountNumber, a.Branch,
        (CurrencyDto)a.Currency, a.OpeningBalance, a.Balance, a.IsActive, a.Notes, used, a.Version);

    private DateTime DayStartUtc(DateOnly day)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (clock.LocalTimeZone.IsInvalidTime(local)) local = local.AddMinutes(30);
        return TimeZoneInfo.ConvertTimeToUtc(local, clock.LocalTimeZone);
    }

    private static string? Clean(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }
}
