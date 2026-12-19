using System.Globalization;
using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Application.Inventory;
using MedicalTrading.Application.Treasury;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Contracts.Suppliers;
using MedicalTrading.Domain.Common;
using MedicalTrading.Domain.Sales;
using MedicalTrading.Domain.Suppliers;
using MedicalTrading.Domain.Treasury;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Suppliers;

/// <summary>
/// Money between us and a supplier (plan 11 §5): payments, how they settle invoices, supplier credit and our own cheques.
/// Every method runs inside the caller's transaction, after the caller locked the supplier (<see cref="IDbLocks.LockSuppliersAsync"/>).
/// <para>
/// The balance is kept in SDG at each invoice's own rate (A1). A payment's value is converted at the payment day's rate; what it
/// settles of a USD invoice is booked at the invoice rate, so paying 100 USD always clears a 100 USD invoice. The difference
/// (exchange difference) is shown on the statement.
/// </para>
/// </summary>
internal sealed class SupplierAccounts(
    IApplicationDbContext db,
    IDbLocks locks,
    ISupplierLedger ledger,
    ITreasuryLedger treasury,
    ICurrentUser user,
    RateBook rates)
{
    public const int MaxParts = 20;
    public const string ChequeDocument = "OutgoingCheque";
    private const decimal Cent = 0.005m;

    // ------------------------------------------------------------ validation

    /// <summary>Checks the payment rows; returns the bank accounts they use.</summary>
    public async Task<Dictionary<long, BankAccount>> ValidatePartsAsync(IReadOnlyList<SupplierPaymentPartInput> parts, Errors errors,
        CancellationToken cancellationToken)
    {
        if (parts.Count > MaxParts) errors.Add("Parts", $"A payment can have at most {MaxParts} rows.");
        var accountIds = parts.Where(p => p.BankAccountId != null).Select(p => p.BankAccountId!.Value).Distinct().ToList();
        var accounts = await db.BankAccounts.AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, cancellationToken);
        var seen = new HashSet<(long, string)>();
        for (var i = 0; i < parts.Count; i++)
        {
            var p = parts[i];
            var at = $"Payment {i + 1}";
            if (!Enum.IsDefined(p.Method) || !Enum.IsDefined(p.Currency)) { errors.Add("Parts", $"{at}: choose the method and currency."); continue; }
            if (p.Amount <= 0 || p.Amount > 1_000_000_000_000m) errors.Add("Parts", $"{at}: enter an amount above zero.");
            else if (decimal.Round(p.Amount, 2) != p.Amount) errors.Add("Parts", $"{at}: the amount can have at most 2 decimal places.");
            if (Text.Clean(p.Notes)?.Length > SupplierPaymentPart.NotesMaxLength) errors.Add("Parts", $"{at}: the note is too long.");
            if (Text.Clean(p.TransactionNo)?.Length > SupplierPaymentPart.ReferenceMaxLength) errors.Add("Parts", $"{at}: the transaction number is too long.");
            switch ((PaymentMethod)p.Method)
            {
                case PaymentMethod.Cash:
                    break; // SDG from the SDG cash box, USD from the USD cash box (plan 12 §3b)
                case PaymentMethod.BankTransfer:
                case PaymentMethod.Cheque:
                    if (p.BankAccountId is not { } a || !accounts.TryGetValue(a, out var account) || !account.IsActive)
                        errors.Add("Parts", $"{at}: choose one of our active bank accounts.");
                    else if (account.Currency != (Currency)p.Currency)
                        errors.Add("Parts", $"{at}: the account {account.Display} is in {account.Currency}; the payment must be too.");
                    if ((PaymentMethod)p.Method == PaymentMethod.Cheque)
                    {
                        var no = Text.Clean(p.ChequeNo);
                        if (no is null || p.ChequeDate is null) errors.Add("Parts", $"{at}: enter the cheque number and the cheque date.");
                        else if (no.Length > OutgoingCheque.ChequeNoMaxLength) errors.Add("Parts", $"{at}: the cheque number is too long.");
                        else if (p.BankAccountId is { } chequeAccount)
                        {
                            // P10: our cheque numbers are unique per bank account.
                            if (!seen.Add((chequeAccount, no))) errors.Add("Parts", $"{at}: cheque {no} is entered twice.");
                            else if (await db.OutgoingCheques.AnyAsync(c => c.BankAccountId == chequeAccount && c.ChequeNo == no, cancellationToken))
                                errors.Add("Parts", $"{at}: cheque {no} of this account was already given.");
                        }
                    }
                    break;
            }
        }
        // Checked again under the lock when the money leaves; this early check stops the document before anything is posted.
        foreach (var group in parts.Where(p => p.Method == PaymentMethodDto.Cash && Enum.IsDefined(p.Currency)).GroupBy(p => (Currency)p.Currency))
        {
            var cash = group.Sum(p => p.Amount);
            if (cash > 0 && await db.CashBoxes.AsNoTracking().Where(b => b.Id == CashBox.For(group.Key)).Select(b => (decimal?)b.Balance)
                    .FirstOrDefaultAsync(cancellationToken) is { } box && cash > box)
                errors.Add("Parts", $"The {group.Key} cash box has only {box:N2} {group.Key}; it cannot pay {cash:N2} {group.Key}.");
        }
        return accounts;
    }

    // ------------------------------------------------------------ payments

    /// <summary>
    /// Posts a payment: its value settles the <paramref name="chosen"/> invoices, then the oldest unpaid ones, and what is left stays
    /// as credit. Cash leaves the cash box, transfers leave their accounts, cheques are recorded as Pending.
    /// </summary>
    /// <param name="fixedRate">
    /// The rate to value the payment at instead of the payment day's: money paid together with a purchase invoice uses the invoice's rate
    /// (plan 12 §4.3, Q9).
    /// </param>
    public async Task<SupplierPayment> PayAsync(Supplier supplier, DateOnly date, string? notes, IReadOnlyList<SupplierPaymentPartInput> parts,
        IReadOnlyList<AllocationInput> chosen, Guid requestId, long? purchaseInvoiceId, CancellationToken cancellationToken, decimal? fixedRate = null)
    {
        var chosenIds = chosen.Select(a => a.PurchaseInvoiceId).Distinct().ToList();
        if (chosenIds.Count != chosen.Count) throw new ValidationException("Allocations", "Each invoice can be chosen only once.");
        var open = await OpenInvoicesAsync(supplier.Id, cancellationToken);
        var needsRate = parts.Any(p => (Currency)p.Currency == Currency.Usd) || open.Any(i => i.Currency == Currency.Usd);
        var rate = fixedRate is > 0 ? fixedRate : await rates.RateOnAsync(date, cancellationToken);
        if (needsRate && rate is not > 0)
            throw new BusinessRuleException($"No exchange rate is set for {date:yyyy-MM-dd}. Set the rate first.");

        var payment = new SupplierPayment
        {
            PaymentNo = await NumberAsync(NumberSequence.SupplierPayment(date.Year), "SPAY", date.Year, cancellationToken),
            SupplierId = supplier.Id,
            PaymentDate = date,
            ExchangeRate = rate ?? 0,
            Notes = Text.Clean(notes),
            RequestId = requestId,
            PurchaseInvoiceId = purchaseInvoiceId,
        };
        var lineNo = 0;
        foreach (var p in parts)
        {
            var currency = (Currency)p.Currency;
            payment.Parts.Add(new SupplierPaymentPart
            {
                LineNo = ++lineNo, Method = (PaymentMethod)p.Method, Currency = currency, Amount = p.Amount,
                AmountSdg = currency == Currency.Sdg ? p.Amount : RateBook.Round2(p.Amount * rate!.Value),
                BankAccountId = (PaymentMethod)p.Method == PaymentMethod.Cash ? null : p.BankAccountId,
                ChequeNo = (PaymentMethod)p.Method == PaymentMethod.Cheque ? Text.Clean(p.ChequeNo) : null,
                ChequeDate = (PaymentMethod)p.Method == PaymentMethod.Cheque ? p.ChequeDate : null,
                TransactionNo = Text.Clean(p.TransactionNo), Notes = Text.Clean(p.Notes),
            });
        }
        payment.ValueSdg = payment.Parts.Sum(p => p.AmountSdg);
        if (payment.ValueSdg <= 0) throw new ValidationException("Parts", "Enter the amount paid.");

        // 1. The invoices the user chose (A14).
        var pending = new Dictionary<long, decimal>();
        var left = payment.ValueSdg;
        foreach (var a in chosen)
        {
            var invoice = open.FirstOrDefault(i => i.Id == a.PurchaseInvoiceId)
                ?? throw new ValidationException("Allocations", "A chosen invoice is not an unpaid invoice of this supplier.");
            if (a.Amount <= 0 || a.Amount > invoice.Remaining + Cent)
                throw new ValidationException("Allocations", $"{invoice.InvoiceNo}: pay between 0 and {invoice.Remaining:N2}.");
            var amount = Math.Min(a.Amount, invoice.Remaining);
            var value = invoice.Currency == Currency.Sdg ? amount : RateBook.Round2(amount * rate!.Value);
            if (value > left + Cent)
                throw new ValidationException("Allocations", $"The payment ({payment.ValueSdg:N2} SDG) is less than the invoices chosen.");
            left -= Math.Min(value, left);
            await SettleAsync(payment, invoice, amount, pending, cancellationToken);
        }

        // 2. What is left settles the oldest unpaid invoices.
        foreach (var invoice in open.Where(i => i.Remaining > 0))
        {
            if (left <= Cent) break;
            decimal amount;
            if (invoice.Currency == Currency.Sdg) { amount = Math.Min(invoice.Remaining, left); left -= amount; }
            else
            {
                amount = Math.Min(invoice.Remaining, RateBook.Floor2(left / rate!.Value));
                if (amount <= 0) continue;
                left -= Math.Min(left, RateBook.Round2(amount * rate.Value));
            }
            await SettleAsync(payment, invoice, amount, pending, cancellationToken);
        }

        // 3. The rest is credit with the supplier.
        payment.UnallocatedSdg = Math.Max(0, RateBook.Round2(left));
        payment.LedgerSdg = payment.Allocations.Sum(a => a.LedgerSdg) + payment.UnallocatedSdg;
        db.SupplierPayments.Add(payment);
        await db.SaveChangesAsync(cancellationToken);

        await PostMoneyAsync(supplier, payment, cancellationToken);
        var difference = payment.ValueSdg - payment.LedgerSdg;
        await ledger.PostAsync(new SupplierPosting(supplier.Id, SupplierEntryType.Payment, payment.Id, payment.PaymentNo, rates.MomentOf(date),
            payment.LedgerSdg, 0, RateBook.Usd(payment.ValueSdg, payment.ExchangeRate) ?? 0, payment.ExchangeRate,
            $"Payment {payment.PaymentNo}" + (Math.Abs(difference) >= 0.01m
                ? $" (paid {payment.ValueSdg:N2} SDG; exchange difference {difference:N2} SDG)" : "")), cancellationToken);
        return payment;
    }

    private async Task PostMoneyAsync(Supplier supplier, SupplierPayment payment, CancellationToken cancellationToken)
    {
        var description = $"{payment.PaymentNo} - {supplier.Name}";
        // Each currency leaves its own cash box (plan 12 §3b); a box may not go below zero (plan 11, decision 2).
        foreach (var group in payment.Parts.Where(p => p.Method == PaymentMethod.Cash).GroupBy(p => p.Currency))
        {
            var cash = group.Sum(p => p.Amount);
            if (cash <= 0) continue;
            var boxId = CashBox.For(group.Key);
            await treasury.PostAsync(new TreasuryPosting(TreasuryAccountKind.CashBox, boxId, TreasuryMovementType.SupplierCash, payment.Id,
                payment.PaymentNo, group.Key, -cash, description), cancellationToken);
            var box = db.CashBoxes.Local.First(b => b.Id == boxId);
            if (box.Balance < 0)
                throw new BusinessRuleException($"The {group.Key} cash box has only {box.Balance + cash:N2} {group.Key}; it cannot pay {cash:N2} {group.Key}.");
        }
        foreach (var group in payment.Parts.Where(p => p.Method == PaymentMethod.BankTransfer).GroupBy(p => p.BankAccountId!.Value))
            await treasury.PostAsync(new TreasuryPosting(TreasuryAccountKind.BankAccount, group.Key, TreasuryMovementType.SupplierTransfer, payment.Id,
                payment.PaymentNo, group.First().Currency, -group.Sum(p => p.Amount), description), cancellationToken);

        var cheques = new List<(SupplierPaymentPart Part, OutgoingCheque Cheque)>();
        foreach (var part in payment.Parts.Where(p => p.Method == PaymentMethod.Cheque))
        {
            var cheque = new OutgoingCheque
            {
                BankAccountId = part.BankAccountId!.Value, ChequeNo = part.ChequeNo!, Currency = part.Currency, Amount = part.Amount,
                AmountSdg = part.AmountSdg, ChequeDate = part.ChequeDate!.Value, SupplierId = supplier.Id, SupplierPaymentId = payment.Id,
                IssuedAtUtc = rates.UtcNow, Notes = part.Notes,
            };
            db.OutgoingCheques.Add(cheque);
            cheques.Add((part, cheque));
        }
        if (cheques.Count == 0) return;
        await db.SaveChangesAsync(cancellationToken);
        foreach (var (part, cheque) in cheques) part.OutgoingChequeId = cheque.Id;
    }

    // ------------------------------------------------------------ settling invoices, credit

    /// <summary>Posted invoices of the supplier with something left to pay, oldest due first (tracked).</summary>
    public async Task<List<PurchaseInvoice>> OpenInvoicesAsync(long supplierId, CancellationToken cancellationToken) =>
        (await db.PurchaseInvoices.Where(i => i.SupplierId == supplierId && i.Status == PurchaseInvoiceStatus.Posted && i.Paid < i.Total)
            .OrderBy(i => i.DueDate).ThenBy(i => i.InvoiceDate).ThenBy(i => i.Id).ToListAsync(cancellationToken))
        .Where(i => i.Remaining > 0).ToList();

    /// <summary>
    /// Settles <paramref name="amount"/> (invoice currency) of an invoice with this (not yet saved) payment; <paramref name="pending"/>
    /// holds what this payment already settled per invoice.
    /// </summary>
    private async Task SettleAsync(SupplierPayment payment, PurchaseInvoice invoice, decimal amount, Dictionary<long, decimal> pending,
        CancellationToken cancellationToken)
    {
        if (amount <= 0) return;
        var ledgerSdg = await LedgerValueAsync(invoice, amount, pending.GetValueOrDefault(invoice.Id), cancellationToken);
        invoice.Paid += amount;
        pending[invoice.Id] = pending.GetValueOrDefault(invoice.Id) + ledgerSdg;
        if (payment.Allocations.FirstOrDefault(a => a.PurchaseInvoiceId == invoice.Id) is { } same)
        {
            same.Amount += amount;
            same.LedgerSdg += ledgerSdg;
            return;
        }
        payment.Allocations.Add(new SupplierPaymentAllocation
        {
            PurchaseInvoiceId = invoice.Id, Amount = amount, LedgerSdg = ledgerSdg, CreatedAtUtc = rates.UtcNow,
        });
    }

    /// <summary>
    /// What settling <paramref name="amount"/> of the invoice takes off the balance: its share of the invoice's SDG value. The last
    /// payment takes exactly what is left, so a fully paid invoice weighs exactly 0 on the balance.
    /// </summary>
    /// <param name="unsaved">Settled on this invoice by allocations not saved yet.</param>
    private async Task<decimal> LedgerValueAsync(PurchaseInvoice invoice, decimal amount, decimal unsaved, CancellationToken cancellationToken)
    {
        if (amount >= invoice.Remaining - Cent)
        {
            var saved = await db.SupplierPaymentAllocations.Where(a => a.PurchaseInvoiceId == invoice.Id)
                .SumAsync(a => (decimal?)a.LedgerSdg, cancellationToken) ?? 0;
            return Math.Max(0, invoice.TotalSdg - saved - unsaved);
        }
        return invoice.Currency == Currency.Sdg ? amount : RateBook.Round2(amount * invoice.ExchangeRate);
    }

    /// <summary>
    /// Supplier credit (payments not yet settling an invoice) settles the unpaid invoices, oldest first. No balance change: the credit
    /// was already taken off the balance when it was paid.
    /// </summary>
    public async Task ApplyCreditAsync(long supplierId, CancellationToken cancellationToken)
    {
        var credits = await db.SupplierPayments.Where(p => p.SupplierId == supplierId && p.UnallocatedSdg > Cent)
            .OrderBy(p => p.PaymentDate).ThenBy(p => p.Id).ToListAsync(cancellationToken);
        if (credits.Count == 0) return;
        var open = await OpenInvoicesAsync(supplierId, cancellationToken);
        foreach (var invoice in open)
        {
            foreach (var payment in credits.Where(p => p.UnallocatedSdg > Cent))
            {
                if (invoice.Remaining <= 0) break;
                var full = await LedgerValueAsync(invoice, invoice.Remaining, 0, cancellationToken);
                decimal amount, value;
                if (payment.UnallocatedSdg >= full - Cent) (amount, value) = (invoice.Remaining, full);
                else
                {
                    amount = invoice.Currency == Currency.Sdg ? payment.UnallocatedSdg : RateBook.Floor2(payment.UnallocatedSdg / invoice.ExchangeRate);
                    if (amount <= 0) continue;
                    value = Math.Min(payment.UnallocatedSdg, await LedgerValueAsync(invoice, amount, 0, cancellationToken));
                }
                invoice.Paid += amount;
                payment.UnallocatedSdg = Math.Max(0, payment.UnallocatedSdg - value);
                db.SupplierPaymentAllocations.Add(new SupplierPaymentAllocation
                {
                    SupplierPaymentId = payment.Id, PurchaseInvoiceId = invoice.Id, Amount = amount, LedgerSdg = value, CreatedAtUtc = rates.UtcNow,
                });
                await db.SaveChangesAsync(cancellationToken);
            }
        }
    }

    /// <summary>A cancelled invoice gives back what was paid on it: that becomes supplier credit again.</summary>
    public async Task ReleaseAllocationsAsync(PurchaseInvoice invoice, CancellationToken cancellationToken)
    {
        var allocations = await db.SupplierPaymentAllocations.Where(a => a.PurchaseInvoiceId == invoice.Id).ToListAsync(cancellationToken);
        var paymentIds = allocations.Select(a => a.SupplierPaymentId).Distinct().ToList();
        var payments = await db.SupplierPayments.Where(p => paymentIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, cancellationToken);
        foreach (var a in allocations) payments[a.SupplierPaymentId].UnallocatedSdg += a.LedgerSdg;
        db.SupplierPaymentAllocations.RemoveRange(allocations);
        invoice.Paid = 0;
    }

    // ------------------------------------------------------------ our cheques (A8)

    /// <summary>The bank pays the cheque: the money leaves the account now.</summary>
    public async Task ClearAsync(OutgoingCheque cheque, bool confirmed, CancellationToken cancellationToken)
    {
        if (cheque.Status != ChequeStatus.Pending) throw new BusinessRuleException("This cheque was already cleared or bounced.");
        if (cheque.ChequeDate > rates.Today && !confirmed)
            throw new BusinessRuleException($"The cheque is dated {cheque.ChequeDate:yyyy-MM-dd}, after today. Confirm to clear it early.");
        var payment = await db.SupplierPayments.AsNoTracking().FirstAsync(p => p.Id == cheque.SupplierPaymentId, cancellationToken);
        await treasury.PostAsync(new TreasuryPosting(TreasuryAccountKind.BankAccount, cheque.BankAccountId, TreasuryMovementType.OutgoingChequeCleared,
            cheque.Id, payment.PaymentNo, cheque.Currency, -cheque.Amount, $"Cheque {cheque.ChequeNo} ({payment.PaymentNo})"), cancellationToken);
        var account = db.BankAccounts.Local.First(a => a.Id == cheque.BankAccountId);
        if (account.Balance < 0 && !confirmed)
            throw new BusinessRuleException($"The account {account.Display} would go below zero ({account.Balance:N2}). Confirm to clear anyway.");
        cheque.Status = ChequeStatus.Cleared;
        cheque.DecidedAtUtc = rates.UtcNow;
        cheque.DecidedByUserId = user.UserId;
    }

    /// <summary>
    /// The cheque bounced: its share of the payment comes back on the balance, taken first from the payment's unused credit, then from
    /// the invoices it settled, newest first (P14).
    /// </summary>
    public async Task BounceAsync(OutgoingCheque cheque, string? reason, CancellationToken cancellationToken)
    {
        if (cheque.Status != ChequeStatus.Pending) throw new BusinessRuleException("This cheque was already cleared or bounced.");
        var payment = await db.SupplierPayments.Include(p => p.Allocations).FirstAsync(p => p.Id == cheque.SupplierPaymentId, cancellationToken);
        var share = payment.ValueSdg <= cheque.AmountSdg + Cent
            ? payment.LedgerSdg
            : Math.Min(payment.LedgerSdg, RateBook.Round2(cheque.AmountSdg * payment.LedgerSdg / payment.ValueSdg));
        payment.ValueSdg = Math.Max(0, payment.ValueSdg - cheque.AmountSdg);
        payment.LedgerSdg -= share;

        var left = share;
        var fromCredit = Math.Min(payment.UnallocatedSdg, left);
        payment.UnallocatedSdg -= fromCredit;
        left -= fromCredit;
        var invoiceIds = payment.Allocations.Select(a => a.PurchaseInvoiceId).ToList();
        var invoices = await db.PurchaseInvoices.Where(i => invoiceIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, cancellationToken);
        foreach (var a in payment.Allocations.OrderByDescending(a => a.CreatedAtUtc).ThenByDescending(a => a.Id).ToList())
        {
            if (left <= 0) break;
            var invoice = invoices[a.PurchaseInvoiceId];
            var take = Math.Min(a.LedgerSdg, left);
            var amount = take >= a.LedgerSdg - Cent ? a.Amount
                : invoice.Currency == Currency.Sdg ? take : Math.Min(a.Amount, RateBook.Round2(take / invoice.ExchangeRate));
            invoice.Paid = Math.Max(0, invoice.Paid - amount);
            a.Amount -= amount;
            a.LedgerSdg -= take;
            left -= take;
            if (a.Amount <= 0 || a.LedgerSdg <= 0) db.SupplierPaymentAllocations.Remove(a);
        }

        if (share > 0)
            await ledger.PostAsync(new SupplierPosting(cheque.SupplierId, SupplierEntryType.ChequeBounced, cheque.Id, payment.PaymentNo, rates.UtcNow,
                0, share, RateBook.Usd(cheque.AmountSdg, payment.ExchangeRate) ?? 0, payment.ExchangeRate,
                $"Cheque {cheque.ChequeNo} bounced" + (Text.Clean(reason) is { } r ? $": {r}" : "")), cancellationToken);
        cheque.Status = ChequeStatus.Bounced;
        cheque.DecidedAtUtc = rates.UtcNow;
        cheque.DecidedByUserId = user.UserId;
        if (Text.Clean(reason) is { } note)
        {
            var notes = cheque.Notes is null ? note : $"{cheque.Notes} | {note}";
            cheque.Notes = notes.Length > OutgoingCheque.NotesMaxLength ? notes[..OutgoingCheque.NotesMaxLength] : notes;
        }
        await db.SaveChangesAsync(cancellationToken);
        await ApplyCreditAsync(cheque.SupplierId, cancellationToken);
    }

    // ------------------------------------------------------------ helpers

    public async Task<string> NumberAsync(string sequence, string prefix, int year, CancellationToken cancellationToken)
    {
        var number = await new NumberSequences(db, locks).NextAsync(sequence, cancellationToken);
        return $"{prefix}-{year.ToString(CultureInfo.InvariantCulture)}-{number.ToString("D6", CultureInfo.InvariantCulture)}";
    }
}
