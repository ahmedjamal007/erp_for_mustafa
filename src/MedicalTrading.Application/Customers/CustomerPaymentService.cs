using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Application.Inventory;
using MedicalTrading.Application.Suppliers;
using MedicalTrading.Application.Treasury;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Customers;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Contracts.Suppliers;
using MedicalTrading.Contracts.Treasury;
using MedicalTrading.Domain.Common;
using MedicalTrading.Domain.Customers;
using MedicalTrading.Domain.Sales;
using MedicalTrading.Domain.Treasury;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Customers;

public interface ICustomerPaymentService
{
    /// <summary>What the customer owes: balance, pending cheques, the most they can pay now and the open invoices, oldest first.</summary>
    Task<CustomerDebtDto> GetDebtAsync(long customerId, CancellationToken cancellationToken = default);

    /// <summary>سداد مديونية عميل (plan 11 §5b). A repeated RequestId returns the first payment.</summary>
    Task<CustomerPaymentDto> CreateAsync(CreateCustomerPaymentRequest request, CancellationToken cancellationToken = default);
    Task<CustomerPaymentDto> GetAsync(long id, CancellationToken cancellationToken = default);
    Task<PagedResult<CustomerPaymentDto>> SearchAsync(CustomerPaymentQuery query, CancellationToken cancellationToken = default);

    /// <summary>The receipt (سند قبض); a real print is counted and later ones are marked as a copy.</summary>
    Task<VoucherPrintDto> PrintAsync(long id, bool preview, CancellationToken cancellationToken = default);

    Task<PaymentOptionsDto> GetOptionsAsync(CancellationToken cancellationToken = default);

    /// <summary>The customer's cheque cleared: the money is in our account and the customer's balance goes down (P13).</summary>
    Task<IncomingChequeDto> ClearChequeAsync(long id, ClearChequeRequest request, CancellationToken cancellationToken = default);

    /// <summary>The customer's cheque bounced: the debt stays; an invoice it paid shows it unpaid again (P14).</summary>
    Task<IncomingChequeDto> BounceChequeAsync(long id, BounceChequeRequest request, CancellationToken cancellationToken = default);
}

internal sealed class CustomerPaymentService(
    IApplicationDbContext db,
    IDbLocks locks,
    IPermissionChecker permissions,
    ICustomerLedger ledger,
    ITreasuryLedger treasury,
    ICurrentUser user,
    RateBook rates) : ICustomerPaymentService
{
    public const int MaxParts = 20;
    private const decimal Cent = 0.005m;

    // ------------------------------------------------------------ debt

    public async Task<CustomerDebtDto> GetDebtAsync(long customerId, CancellationToken cancellationToken = default)
    {
        var c = await db.Customers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == customerId, cancellationToken)
            ?? throw new NotFoundException("Customer", customerId);
        var pending = await PendingChequesAsync(customerId, cancellationToken);
        var rate = await rates.RateOnAsync(rates.Today, cancellationToken);
        var open = await OpenInvoicesAsync(customerId, cancellationToken);
        var alertDays = await db.CustomerSettings.AsNoTracking().Select(s => (int?)s.DebtAlertDays).FirstOrDefaultAsync(cancellationToken)
            ?? CustomerSettings.DefaultDebtAlertDays;
        OverdueDto? overdue = null;
        var old = open.Where(i => alertDays > 0 && i.Days > alertDays).ToList();
        if (old.Count > 0) overdue = new OverdueDto(old.Sum(i => i.OpenSdg), rates.LocalDate(old[0].DateUtc), old[0].Days);
        return new CustomerDebtDto(c.Id, c.Code, c.Name, c.Mobile, c.BalanceSdg, RateBook.Usd(c.BalanceSdg, rate), pending,
            Math.Max(0, c.BalanceSdg - pending), rate, overdue, open);
    }

    private async Task<decimal> PendingChequesAsync(long customerId, CancellationToken cancellationToken) =>
        await db.IncomingCheques.Where(x => x.CustomerId == customerId && x.Status == ChequeStatus.Pending)
            .SumAsync(x => (decimal?)x.AmountSdg, cancellationToken) ?? 0;

    /// <summary>The invoices the customer's payments do not cover yet: all credits settle the oldest debits first (as the overdue alert counts).</summary>
    private async Task<List<CustomerOpenInvoiceDto>> OpenInvoicesAsync(long customerId, CancellationToken cancellationToken)
    {
        var entries = db.CustomerLedgerEntries.AsNoTracking().Where(e => e.CustomerId == customerId);
        var credits = await entries.SumAsync(e => (decimal?)e.CreditSdg, cancellationToken) ?? 0;
        var debts = await entries.Where(e => e.DebitSdg > 0).OrderBy(e => e.EntryDateUtc).ThenBy(e => e.Id)
            .Select(e => new { e.SourceId, e.DocumentNumber, e.EntryDateUtc, e.DebitSdg }).ToListAsync(cancellationToken);
        var today = rates.Today;
        var open = new List<CustomerOpenInvoiceDto>();
        foreach (var d in debts)
        {
            if (credits >= d.DebitSdg) { credits -= d.DebitSdg; continue; }
            var left = d.DebitSdg - credits;
            credits = 0;
            open.Add(new CustomerOpenInvoiceDto(d.SourceId, d.DocumentNumber, d.EntryDateUtc, d.DebitSdg, left,
                today.DayNumber - rates.LocalDate(d.EntryDateUtc).DayNumber));
        }
        return open;
    }

    // ------------------------------------------------------------ create

    public async Task<CustomerPaymentDto> CreateAsync(CreateCustomerPaymentRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.RequestId == Guid.Empty) throw new ValidationException("RequestId", "A request id is required.");
        if (await db.CustomerPayments.Where(p => p.RequestId == request.RequestId).Select(p => (long?)p.Id).FirstOrDefaultAsync(cancellationToken)
            is { } existing)
            return await GetAsync(existing, cancellationToken);

        var parts = request.Parts ?? [];
        var errors = new Errors();
        if (parts.Count == 0) errors.Add("Parts", "Enter how the customer paid.");
        if (parts.Count > MaxParts) errors.Add("Parts", $"A payment can have at most {MaxParts} rows.");
        if (Text.Clean(request.Notes)?.Length > CustomerPayment.NotesMaxLength) errors.Add("Notes", "The notes are too long.");
        await ValidatePartsAsync(parts, errors, cancellationToken);
        errors.ThrowIfAny();

        long id;
        await using (var transaction = await locks.BeginAsync(cancellationToken))
        {
            await locks.LockCustomersAsync([request.CustomerId], cancellationToken);
            if (await db.CustomerPayments.Where(p => p.RequestId == request.RequestId).Select(p => (long?)p.Id).FirstOrDefaultAsync(cancellationToken)
                is { } saved)
                return await GetAsync(saved, cancellationToken);
            var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == request.CustomerId, cancellationToken)
                ?? throw new ValidationException("CustomerId", "Choose the customer.");
            if (customer.IsCashCustomer) throw new BusinessRuleException("The cash customer has no debt to pay.");
            // P12: dated today; USD is converted at today's rate.
            var rate = await rates.RateOnAsync(rates.Today, cancellationToken);
            if (rate is not > 0 && parts.Any(p => p.Currency == CurrencyDto.Usd))
                throw new BusinessRuleException("No exchange rate has been set. Set today's rate first.");

            var now = rates.UtcNow;
            var payment = new CustomerPayment
            {
                PaymentNo = await NumberAsync(cancellationToken),
                CustomerId = customer.Id,
                PaidAtUtc = now,
                ExchangeRate = rate ?? 0,
                Notes = Text.Clean(request.Notes),
                RequestId = request.RequestId,
                AmountInWords = "",
            };
            var lineNo = 0;
            foreach (var p in parts)
            {
                var sdg = p.Currency == CurrencyDto.Sdg ? p.Amount : RateBook.Round2(p.Amount * rate!.Value);
                payment.Parts.Add(new CustomerPaymentPart
                {
                    LineNo = ++lineNo, Method = (PaymentMethod)p.Method, Currency = (Currency)p.Currency, Amount = p.Amount, AmountSdg = sdg,
                    AmountUsd = p.Currency == CurrencyDto.Usd ? p.Amount : RateBook.Usd(sdg, rate) ?? 0,
                    BankAccountId = p.Method == PaymentMethodDto.Cash ? null : p.BankAccountId,
                    BankId = p.Method == PaymentMethodDto.Cheque ? p.BankId : null,
                    ChequeNo = p.Method == PaymentMethodDto.Cheque ? Text.Clean(p.ChequeNo) : null,
                    ChequeDate = p.Method == PaymentMethodDto.Cheque ? p.ChequeDate : null,
                    TransactionNo = Text.Clean(p.TransactionNo), Notes = Text.Clean(p.Notes),
                });
            }
            payment.AmountSdg = payment.Parts.Sum(p => p.AmountSdg);
            payment.AmountUsd = RateBook.Usd(payment.AmountSdg, rate) ?? 0;
            payment.AmountInWords = ArabicAmountInWords.Sdg(payment.AmountSdg);
            payment.CreditedSdg = payment.Parts.Where(p => p.Method != PaymentMethod.Cheque).Sum(p => p.AmountSdg);

            // P11: never more than is owed, counting the cheques still pending (customers do not get a credit balance).
            var max = Math.Max(0, customer.BalanceSdg - await PendingChequesAsync(customer.Id, cancellationToken));
            if (payment.AmountSdg > max + Cent)
                throw new BusinessRuleException($"The customer owes {max:N2} SDG (after the cheques still pending); the payment is {payment.AmountSdg:N2} SDG.");

            payment.BalanceBeforeSdg = customer.BalanceSdg;
            db.CustomerPayments.Add(payment);
            await db.SaveChangesAsync(cancellationToken);

            var description = $"{payment.PaymentNo} - {customer.Name}";
            var cash = payment.Parts.Where(p => p.Method == PaymentMethod.Cash).Sum(p => p.Amount);
            await treasury.PostAsync(new TreasuryPosting(TreasuryAccountKind.CashBox, CashBox.MainId, TreasuryMovementType.CustomerPaymentCash, payment.Id,
                payment.PaymentNo, Currency.Sdg, cash, description), cancellationToken);
            foreach (var group in payment.Parts.Where(p => p.Method == PaymentMethod.BankTransfer).GroupBy(p => p.BankAccountId!.Value))
                await treasury.PostAsync(new TreasuryPosting(TreasuryAccountKind.BankAccount, group.Key, TreasuryMovementType.CustomerPaymentTransfer,
                    payment.Id, payment.PaymentNo, group.First().Currency, group.Sum(p => p.Amount), description), cancellationToken);
            var cheques = new List<(CustomerPaymentPart Part, IncomingCheque Cheque)>();
            foreach (var p in payment.Parts.Where(p => p.Method == PaymentMethod.Cheque))
            {
                var cheque = new IncomingCheque
                {
                    BankId = p.BankId!.Value, ChequeNo = p.ChequeNo!, TransactionNo = p.TransactionNo!, Currency = p.Currency, Amount = p.Amount,
                    ExchangeRate = payment.ExchangeRate, AmountSdg = p.AmountSdg, AmountUsd = p.AmountUsd, ChequeDate = p.ChequeDate!.Value,
                    CustomerId = customer.Id, CustomerPaymentId = payment.Id, DepositBankAccountId = p.BankAccountId, ReceivedAtUtc = now, Notes = p.Notes,
                };
                db.IncomingCheques.Add(cheque);
                cheques.Add((p, cheque));
            }
            if (payment.CreditedSdg > 0)
                await ledger.PostAsync(new CustomerPosting(customer.Id, CustomerEntryType.DebtPayment, payment.Id, payment.PaymentNo, now, 0,
                    payment.CreditedSdg, RateBook.Usd(payment.CreditedSdg, rate) ?? 0, payment.ExchangeRate, $"Payment {payment.PaymentNo}"), cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            foreach (var (part, cheque) in cheques) part.IncomingChequeId = cheque.Id;
            payment.BalanceAfterSdg = customer.BalanceSdg;
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            id = payment.Id;
        }
        return await GetAsync(id, cancellationToken);
    }

    private async Task ValidatePartsAsync(IReadOnlyList<CustomerPaymentPartInput> parts, Errors errors, CancellationToken cancellationToken)
    {
        var accountIds = parts.Where(p => p.BankAccountId != null).Select(p => p.BankAccountId!.Value).Distinct().ToList();
        var accounts = await db.BankAccounts.AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, cancellationToken);
        var bankIds = parts.Where(p => p.BankId != null).Select(p => p.BankId!.Value).Distinct().ToList();
        var banks = await db.Banks.AsNoTracking().Where(b => bankIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, cancellationToken);
        var seen = new HashSet<(long, string)>();
        for (var i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            var at = $"Payment {i + 1}";
            if (!Enum.IsDefined(p.Method) || !Enum.IsDefined(p.Currency)) { errors.Add("Parts", $"{at}: choose the method and currency."); continue; }
            if (p.Amount <= 0 || p.Amount > 1_000_000_000_000m) errors.Add("Parts", $"{at}: enter an amount above zero.");
            else if (decimal.Round(p.Amount, 2) != p.Amount) errors.Add("Parts", $"{at}: the amount can have at most 2 decimal places.");
            if (Text.Clean(p.Notes)?.Length > CustomerPaymentPart.NotesMaxLength) errors.Add("Parts", $"{at}: the note is too long.");
            var transaction = Text.Clean(p.TransactionNo);
            if (transaction?.Length > IncomingCheque.TransactionNoMaxLength) errors.Add("Parts", $"{at}: the transaction number is too long.");
            switch (p.Method)
            {
                case PaymentMethodDto.Cash:
                    if (p.Currency != CurrencyDto.Sdg) errors.Add("Parts", $"{at}: cash is received in SDG only (the cash box holds SDG).");
                    break;
                case PaymentMethodDto.BankTransfer:
                    if (p.BankAccountId is not { } a || !accounts.TryGetValue(a, out var account) || !account.IsActive)
                        errors.Add("Parts", $"{at}: choose an active bank account for the transfer.");
                    else if (account.Currency != (Currency)p.Currency)
                        errors.Add("Parts", $"{at}: the account {account.Display} receives {account.Currency} only.");
                    if (transaction is null) errors.Add("Parts", $"{at}: enter the transfer's transaction number.");
                    break;
                case PaymentMethodDto.Cheque:
                    var no = Text.Clean(p.ChequeNo);
                    if (p.BankId is not { } b || !banks.TryGetValue(b, out var bank) || !bank.IsActive) errors.Add("Parts", $"{at}: choose the cheque's bank.");
                    if (no is null || transaction is null || p.ChequeDate is null)
                        errors.Add("Parts", $"{at}: enter the cheque number, transaction number and cheque date.");
                    else if (no.Length > IncomingCheque.ChequeNoMaxLength) errors.Add("Parts", $"{at}: the cheque number is too long.");
                    // P13 / K11: the account it will be deposited into must take the cheque's currency.
                    if (p.BankAccountId is { } d)
                    {
                        if (!accounts.TryGetValue(d, out var deposit) || !deposit.IsActive) errors.Add("Parts", $"{at}: choose an active deposit account.");
                        else if (deposit.Currency != (Currency)p.Currency) errors.Add("Parts", $"{at}: the deposit account {deposit.Display} takes {deposit.Currency} only.");
                    }
                    if (p.BankId is { } bankId && no is not null)
                    {
                        if (!seen.Add((bankId, no))) errors.Add("Parts", $"{at}: cheque {no} is entered twice.");
                        else if (await db.IncomingCheques.AnyAsync(c => c.BankId == bankId && c.ChequeNo == no, cancellationToken))
                            errors.Add("Parts", $"{at}: cheque {no} of this bank is already recorded.");
                    }
                    break;
            }
        }
    }

    private async Task<string> NumberAsync(CancellationToken cancellationToken)
    {
        var year = rates.Today.Year;
        var n = await new NumberSequences(db, locks).NextAsync(NumberSequence.CustomerPayment(year), cancellationToken);
        return $"RCP-{year}-{n:D6}";
    }

    // ------------------------------------------------------------ queries, printing

    public Task<PaymentOptionsDto> GetOptionsAsync(CancellationToken cancellationToken = default) => PaymentOptions.LoadAsync(db, rates, cancellationToken);

    public async Task<CustomerPaymentDto> GetAsync(long id, CancellationToken cancellationToken = default) =>
        (await LoadAsync(db.CustomerPayments.Where(p => p.Id == id), cancellationToken)).FirstOrDefault() ?? throw new NotFoundException("Payment", id);

    public async Task<PagedResult<CustomerPaymentDto>> SearchAsync(CustomerPaymentQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var payments = db.CustomerPayments.AsNoTracking();
        if (query.CustomerId is { } customerId) payments = payments.Where(p => p.CustomerId == customerId);
        if (query.From is { } from) { var f = rates.DayStartUtc(from); payments = payments.Where(p => p.PaidAtUtc >= f); }
        if (query.To is { } to) { var t = rates.DayStartUtc(to.AddDays(1)); payments = payments.Where(p => p.PaidAtUtc < t); }
        if (Text.Clean(query.Search) is { } search)
            payments = payments.Where(p => p.PaymentNo.Contains(search) || db.Customers.Any(c => c.Id == p.CustomerId && (c.Name.Contains(search) || c.Code == search))
                || p.Parts.Any(x => x.ChequeNo == search || x.TransactionNo == search));
        var total = await payments.CountAsync(cancellationToken);
        var items = await LoadAsync(payments.OrderByDescending(p => p.PaidAtUtc).ThenByDescending(p => p.Id).Skip(query.Skip).Take(query.Take), cancellationToken);
        return new PagedResult<CustomerPaymentDto>([.. items.OrderByDescending(p => p.PaidAtUtc).ThenByDescending(p => p.Id)], query.Page, query.Take, total);
    }

    private async Task<List<CustomerPaymentDto>> LoadAsync(IQueryable<CustomerPayment> query, CancellationToken cancellationToken)
    {
        var payments = await query.AsNoTracking().Include(p => p.Parts).ToListAsync(cancellationToken);
        if (payments.Count == 0) return [];
        var customerIds = payments.Select(p => p.CustomerId).Distinct().ToList();
        var customers = await db.Customers.IgnoreQueryFilters().AsNoTracking().Where(c => customerIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, cancellationToken);
        var parts = payments.SelectMany(p => p.Parts).ToList();
        var accountIds = parts.Where(p => p.BankAccountId != null).Select(p => p.BankAccountId!.Value).Distinct().ToList();
        var accounts = await db.BankAccounts.AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Display, cancellationToken);
        var bankIds = parts.Where(p => p.BankId != null).Select(p => p.BankId!.Value).Distinct().ToList();
        var banks = await db.Banks.AsNoTracking().Where(b => bankIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.NameAr, cancellationToken);
        var chequeIds = parts.Where(p => p.IncomingChequeId != null).Select(p => p.IncomingChequeId!.Value).ToList();
        var cheques = await db.IncomingCheques.AsNoTracking().Where(c => chequeIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Status, cancellationToken);
        var userIds = payments.Select(p => p.CreatedByUserId).Distinct().ToList();
        var users = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, cancellationToken);
        return [.. payments.Select(p =>
        {
            var c = customers[p.CustomerId];
            return new CustomerPaymentDto(p.Id, p.PaymentNo, c.Id, c.Code, c.Name, p.PaidAtUtc, p.ExchangeRate, p.AmountSdg, p.AmountUsd, p.CreditedSdg,
                p.BalanceBeforeSdg, p.BalanceAfterSdg, p.AmountInWords, p.Notes, p.CreatedByUserId is { } u ? users.GetValueOrDefault(u) : null,
                [.. p.Parts.OrderBy(x => x.LineNo).Select(x => new CustomerPaymentPartDto(x.LineNo, (PaymentMethodDto)x.Method, (CurrencyDto)x.Currency,
                    x.Amount, x.AmountSdg, x.BankAccountId is { } a ? accounts.GetValueOrDefault(a) : null, x.BankId is { } b ? banks.GetValueOrDefault(b) : null,
                    x.ChequeNo, x.TransactionNo, x.ChequeDate, x.IncomingChequeId is { } ch && cheques.TryGetValue(ch, out var s) ? (ChequeStatusDto)s : null))]);
        })];
    }

    public async Task<VoucherPrintDto> PrintAsync(long id, bool preview, CancellationToken cancellationToken = default)
    {
        var payment = await db.CustomerPayments.FirstOrDefaultAsync(p => p.Id == id, cancellationToken) ?? throw new NotFoundException("Payment", id);
        var isCopy = payment.PrintCount > 0;
        if (!preview)
        {
            payment.PrintCount++;
            await db.SaveChangesAsync(cancellationToken);
        }
        var p = await GetAsync(id, cancellationToken);
        return new VoucherPrintDto(VoucherKindDto.CustomerReceipt, p.PaymentNo, p.PaidAtUtc, p.CustomerCode, p.CustomerName, p.AmountSdg, p.AmountUsd,
            p.ExchangeRate, p.AmountInWords,
            [.. p.Parts.Select(x => new VoucherLineDto(x.Method, x.Currency, x.Amount,
                x.Method == PaymentMethodDto.Cheque
                    ? $"{x.Bank} - شيك رقم {x.ChequeNo} بتاريخ {x.ChequeDate:yyyy-MM-dd} (خاضع لصرف الشيك)"
                    : SupplierPaymentService.Details(x.Account, null, null, x.TransactionNo)))],
            p.BalanceBeforeSdg, p.BalanceAfterSdg, p.ReceivedBy, p.Notes, [], await PrintHeaders.LoadAsync(db, cancellationToken), isCopy);
    }

    // ------------------------------------------------------------ cheques (P13, P14)

    public async Task<IncomingChequeDto> ClearChequeAsync(long id, ClearChequeRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await DecideAsync(id, request.Version, async cheque =>
        {
            var accountId = request.DepositBankAccountId ?? cheque.DepositBankAccountId
                ?? throw new ValidationException("DepositBankAccountId", "Choose the account the cheque was deposited into.");
            var account = await db.BankAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId, cancellationToken);
            if (account is null || !account.IsActive) throw new ValidationException("DepositBankAccountId", "Choose an active bank account.");
            if (account.Currency != cheque.Currency)
                throw new ValidationException("DepositBankAccountId", $"The account {account.Display} takes {account.Currency} only; the cheque is in {cheque.Currency}.");
            if (cheque.ChequeDate > rates.Today && !request.Confirmed)
                throw new BusinessRuleException($"The cheque is dated {cheque.ChequeDate:yyyy-MM-dd}, after today. Confirm to clear it early.");
            var doc = await DocumentNoAsync(cheque, cancellationToken);
            await treasury.PostAsync(new TreasuryPosting(TreasuryAccountKind.BankAccount, accountId, TreasuryMovementType.IncomingChequeCleared, cheque.Id,
                doc, cheque.Currency, cheque.Amount, $"Cheque {cheque.ChequeNo} ({doc})"), cancellationToken);
            // Q2: the value fixed when the cheque was received.
            await ledger.PostAsync(new CustomerPosting(cheque.CustomerId, CustomerEntryType.ChequeCleared, cheque.Id, doc, rates.UtcNow, 0, cheque.AmountSdg,
                cheque.AmountUsd, cheque.ExchangeRate, $"Cheque {cheque.ChequeNo} cleared"), cancellationToken);
            cheque.DepositBankAccountId = accountId;
            cheque.Status = ChequeStatus.Cleared;
        }, cancellationToken);
        return await ChequeAsync(id, cancellationToken);
    }

    public async Task<IncomingChequeDto> BounceChequeAsync(long id, BounceChequeRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var reason = Text.Clean(request.Reason);
        if (reason?.Length > 200) throw new ValidationException("Reason", "The reason is too long.");
        await DecideAsync(id, request.Version, async cheque =>
        {
            // P14: the invoice it paid is unpaid again by that much. The customer balance never counted the cheque.
            if (cheque.SalesInvoiceId is { } invoiceId
                && await db.SalesInvoices.FirstOrDefaultAsync(i => i.Id == invoiceId, cancellationToken) is { } invoice)
            {
                invoice.PaidSdg -= cheque.AmountSdg;
                invoice.RemainingSdg += cheque.AmountSdg;
                invoice.PaidUsd -= cheque.AmountUsd;
                invoice.RemainingUsd += cheque.AmountUsd;
            }
            cheque.Status = ChequeStatus.Bounced;
            if (reason is not null)
            {
                var notes = cheque.Notes is null ? reason : $"{cheque.Notes} | {reason}";
                cheque.Notes = notes.Length > IncomingCheque.NotesMaxLength ? notes[..IncomingCheque.NotesMaxLength] : notes;
            }
        }, cancellationToken);
        return await ChequeAsync(id, cancellationToken);
    }

    private async Task DecideAsync(long id, int version, Func<IncomingCheque, Task> decide, CancellationToken cancellationToken)
    {
        if (!await permissions.HasAsync(Permissions.Treasury.IncomingChequesManage, cancellationToken) && !await permissions.IsAdministratorAsync(cancellationToken))
            throw new ForbiddenException("Clearing or bouncing customers' cheques needs the 'Customers' cheques' permission.");
        await using var transaction = await locks.BeginAsync(cancellationToken);
        var customerId = await db.IncomingCheques.Where(c => c.Id == id).Select(c => (long?)c.CustomerId).FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("Cheque", id);
        await locks.LockCustomersAsync([customerId], cancellationToken);
        var cheque = await db.IncomingCheques.FirstAsync(c => c.Id == id, cancellationToken);
        if (cheque.Version != version) throw new ConflictException("This cheque was changed by someone else. Reload and try again.");
        if (cheque.Status != ChequeStatus.Pending) throw new BusinessRuleException("This cheque was already cleared or bounced.");
        await decide(cheque);
        cheque.DecidedAtUtc = rates.UtcNow;
        cheque.DecidedByUserId = user.UserId;
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    private async Task<string> DocumentNoAsync(IncomingCheque cheque, CancellationToken cancellationToken)
    {
        if (cheque.CustomerPaymentId is { } p)
            return await db.CustomerPayments.Where(x => x.Id == p).Select(x => x.PaymentNo).FirstAsync(cancellationToken);
        if (cheque.SalesInvoiceId is { } i)
            return await db.SalesInvoices.Where(x => x.Id == i).Select(x => x.InvoiceNo).FirstAsync(cancellationToken);
        return cheque.ChequeNo;
    }

    private async Task<IncomingChequeDto> ChequeAsync(long id, CancellationToken cancellationToken) =>
        (await TreasuryCheques.QueryAsync(db, q => q.Where(x => x.c.Id == id), 0, 1, cancellationToken)).Single();
}
