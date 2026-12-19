using System.Globalization;
using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Application.Customers;
using MedicalTrading.Application.Inventory;
using MedicalTrading.Application.Notifications;
using MedicalTrading.Application.Treasury;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Customers;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Contracts.Treasury;
using MedicalTrading.Domain.Common;
using MedicalTrading.Domain.Customers;
using MedicalTrading.Domain.Inventory;
using MedicalTrading.Domain.Sales;
using MedicalTrading.Domain.Treasury;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Sales;

public interface ISalesService
{
    Task<PosOptionsDto> GetOptionsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PosProductDto>> SearchProductsAsync(string? search, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PosBatchDto>> GetBatchesAsync(long productId, CancellationToken cancellationToken = default);

    /// <summary>The user's open drafts (administrators: all open drafts when <paramref name="all"/>).</summary>
    Task<IReadOnlyList<DraftSummaryDto>> GetDraftsAsync(bool all, CancellationToken cancellationToken = default);
    Task<DraftDto> CreateDraftAsync(CancellationToken cancellationToken = default);
    Task<DraftDto> GetDraftAsync(long id, CancellationToken cancellationToken = default);
    Task<DraftDto> SaveDraftAsync(long id, SaveDraftRequest request, CancellationToken cancellationToken = default);
    /// <summary>Deletes a draft: your own, or any pending invoice (plan 13).</summary>
    Task DeleteDraftAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>"Save invoice" (plan 13): the draft leaves your tabs and waits in Pending invoices. Needs a customer and an item.</summary>
    Task SavePendingAsync(long id, SavePendingRequest request, CancellationToken cancellationToken = default);

    /// <summary>Every pending invoice, oldest first. All POS users see all of them (plan 13 Q1).</summary>
    Task<IReadOnlyList<PendingInvoiceDto>> GetPendingAsync(CancellationToken cancellationToken = default);

    /// <summary>Takes a pending invoice into your own tabs (to edit or confirm it); it is no longer pending.</summary>
    Task<DraftDto> TakePendingAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>Plan 10 §5: one transaction, exactly once (a repeated call returns the same invoice).</summary>
    Task<SalesInvoiceDto> ConfirmAsync(long id, ConfirmDraftRequest request, CancellationToken cancellationToken = default);

    Task<PagedResult<SalesInvoiceListItemDto>> SearchInvoicesAsync(SalesInvoiceQuery query, CancellationToken cancellationToken = default);

    /// <summary>Today's invoices only, counted and summed in the database (R20): all, cash (nothing remaining), credit.</summary>
    Task<SalesTodaySummaryDto> GetTodaySummaryAsync(CancellationToken cancellationToken = default);
    Task<SalesInvoiceDto> GetInvoiceAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>
    /// What to print. A real print (or saved PDF) is counted; from the second one on it is a copy («نسخة») and needs sales.reprint.
    /// A <paramref name="preview"/> is not counted and shows what the next print will look like.
    /// </summary>
    Task<InvoicePrintDto> PrintAsync(long id, bool preview, CancellationToken cancellationToken = default);
}

internal sealed class SalesService(
    IApplicationDbContext db,
    IDbLocks locks,
    ICurrentUser user,
    IPermissionChecker permissions,
    ICustomerService customers,
    ICustomerLedger customerLedger,
    ITreasuryLedger treasuryLedger,
    INotificationSink notifications,
    TimeProvider clock) : ISalesService
{
    public const int MaxLines = 300;
    public const int MaxPayments = 20;
    public const int MaxQuantity = 1_000_000;
    public const string StockDocumentType = "SalesInvoice";

    /// <summary>What the current user may do, and today's rate (read once per call).</summary>
    private sealed record UserContext(long UserId, bool IsAdmin, decimal MaxDiscountPercent, bool CanDiscount, bool CanChangePrice, bool CanGiveBonus,
        decimal? Rate, DateOnly Today);

    // ================================================================ options, products, batches

    public async Task<PosOptionsDto> GetOptionsAsync(CancellationToken cancellationToken = default)
    {
        var ctx = await ContextAsync(cancellationToken);
        var accounts = await db.BankAccounts.AsNoTracking().Where(a => a.IsActive).OrderByDescending(a => a.Id).ToListAsync(cancellationToken);
        var banks = await db.Banks.AsNoTracking().Where(b => b.IsActive).OrderBy(b => b.NameAr)
            .Select(b => new PosBankDto(b.Id, b.NameAr)).ToListAsync(cancellationToken);
        var cashId = await db.Customers.AsNoTracking().Where(c => c.IsCashCustomer).Select(c => c.Id).FirstOrDefaultAsync(cancellationToken);
        var cash = await customers.GetLookupAsync(cashId, cancellationToken)
            ?? throw new BusinessRuleException("The cash customer is missing. Restart the server.");
        return new PosOptionsDto([.. accounts.Select(a => new PosBankAccountDto(a.Id, a.Display, (CurrencyDto)a.Currency))], banks,
            accounts.FirstOrDefault()?.Id, ctx.Rate, ctx.CanDiscount ? ctx.MaxDiscountPercent : 0, ctx.CanChangePrice, ctx.CanGiveBonus, cash);
    }

    public async Task<IReadOnlyList<PosProductDto>> SearchProductsAsync(string? search, CancellationToken cancellationToken = default)
    {
        var q = Clean(search);
        if (q is null) return [];
        var today = Today();
        // Only batches that still have stock count; expired ones are reported apart (they are not sold automatically).
        // (A batch without expiry stores a far-future date, so the plain date comparison is right; HasExpiry is not a column.)
        return await db.Products.AsNoTracking()
            .Where(p => p.IsActive && (p.Code == q || p.Barcode == q || p.NameAr.Contains(q) || (p.NameEn != null && p.NameEn.Contains(q))))
            .OrderByDescending(p => p.Barcode == q || p.Code == q).ThenBy(p => p.NameAr)
            .Take(30)
            .Select(p => new PosProductDto(p.Id, p.Code, p.Barcode, p.NameAr, p.NameEn, p.RetailPriceSdg,
                p.Batches.Where(b => b.QuantityOnHand > 0 && b.ExpiryDate >= today).Sum(b => (int?)b.QuantityOnHand) ?? 0,
                p.HasExpiry,
                p.Batches.Where(b => b.QuantityOnHand > 0 && b.ExpiryDate < today).Sum(b => (int?)b.QuantityOnHand) ?? 0))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PosBatchDto>> GetBatchesAsync(long productId, CancellationToken cancellationToken = default)
    {
        var today = Today();
        var warningDays = await db.InventorySettings.AsNoTracking().Select(s => (int?)s.ExpiryWarningDays).FirstOrDefaultAsync(cancellationToken)
            ?? InventorySettings.DefaultExpiryWarningDays;
        var batches = await db.StockBatches.AsNoTracking().Where(b => b.ProductId == productId && b.QuantityOnHand > 0)
            .OrderBy(b => b.ExpiryDate).ThenBy(b => b.Id).ToListAsync(cancellationToken);
        return [.. batches.Select(b => new PosBatchDto(b.Id, b.BatchNo, StockBatch.Shown(b.ExpiryDate), b.QuantityOnHand,
            !b.HasExpiry ? ExpiryStateDto.Ok
            : b.ExpiryDate < today ? ExpiryStateDto.Expired
            : b.ExpiryDate <= today.AddDays(warningDays) ? ExpiryStateDto.ExpiringSoon : ExpiryStateDto.Ok))];
    }

    // ================================================================ drafts

    public async Task<IReadOnlyList<DraftSummaryDto>> GetDraftsAsync(bool all, CancellationToken cancellationToken = default)
    {
        var userId = RequireUser();
        var isAdmin = await permissions.IsAdministratorAsync(cancellationToken);
        var drafts = db.PosDrafts.AsNoTracking().Where(d => d.ConfirmedInvoiceId == null && d.PendingAtUtc == null);
        if (!(all && isAdmin)) drafts = drafts.Where(d => d.OwnerUserId == userId);
        var rows = await (from d in drafts
                          join c in db.Customers on d.CustomerId equals (long?)c.Id into cs
                          from c in cs.DefaultIfEmpty()
                          join u in db.Users on d.OwnerUserId equals u.Id
                          orderby d.CreatedAtUtc
                          select new { d.Id, Customer = c != null ? c.Name : null, Lines = d.Lines.Count, d.UpdatedAtUtc, Owner = u.FullName })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => new DraftSummaryDto(r.Id, r.Customer, r.Lines, 0, r.UpdatedAtUtc, r.Owner))];
    }

    public async Task<DraftDto> CreateDraftAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var draft = new PosDraft { OwnerUserId = RequireUser(), CreatedAtUtc = now, UpdatedAtUtc = now, Version = 1 };
        db.PosDrafts.Add(draft);
        await db.SaveChangesAsync(cancellationToken);
        return await GetDraftAsync(draft.Id, cancellationToken);
    }

    public async Task<DraftDto> GetDraftAsync(long id, CancellationToken cancellationToken = default)
    {
        var ctx = await ContextAsync(cancellationToken);
        var draft = await LoadDraftAsync(id, ctx, tracking: false, cancellationToken);
        return (await EvaluateAsync(draft, ctx, tracking: false, cancellationToken)).Dto;
    }

    public async Task<DraftDto> SaveDraftAsync(long id, SaveDraftRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateShape(request);
        var ctx = await ContextAsync(cancellationToken);
        var draft = await LoadDraftAsync(id, ctx, tracking: true, cancellationToken);
        if (draft.ConfirmedInvoiceId is not null)
            throw new BusinessRuleException("This invoice is already confirmed and cannot be changed.");
        if (draft.IsPending) throw new BusinessRuleException(PendingMessage);
        if (draft.Version != request.Version)
            throw new ConflictException("This draft was changed in another window. Reload it.");

        draft.CustomerId = request.CustomerId;
        draft.DiscountType = (DiscountType)request.DiscountType;
        draft.DiscountValue = request.DiscountType == DiscountTypeDto.None ? 0 : request.DiscountValue;
        draft.Notes = Clean(request.Notes);
        db.PosDraftLines.RemoveRange(draft.Lines);
        db.PosDraftPayments.RemoveRange(draft.Payments);
        draft.Lines = [.. request.Lines.Select((l, i) => new PosDraftLine
        {
            LineNo = i + 1, ProductId = l.ProductId, BatchId = l.BatchId, Quantity = l.Quantity, BonusQuantity = l.BonusQuantity,
            UnitPriceSdg = l.PriceOverridden ? SalesMath.Round(l.UnitPriceSdg) : 0, PriceOverridden = l.PriceOverridden,
        })];
        draft.Payments = [.. request.Payments.Select((p, i) => new PosDraftPayment
        {
            LineNo = i + 1, Method = (PaymentMethod)p.Method, Currency = (Currency)p.Currency, Amount = SalesMath.Round(p.Amount),
            BankAccountId = p.Method == PaymentMethodDto.Cash ? null : p.BankAccountId,
            BankId = p.Method == PaymentMethodDto.Cheque ? p.BankId : null,
            ChequeNo = p.Method == PaymentMethodDto.Cheque ? Clean(p.ChequeNo) : null,
            TransactionNo = p.Method == PaymentMethodDto.Cash ? null : Clean(p.TransactionNo),
            ChequeDate = p.Method == PaymentMethodDto.Cheque ? p.ChequeDate : null,
            Notes = Clean(p.Notes),
        })];
        draft.Version++;
        draft.UpdatedAtUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(cancellationToken);
        return (await EvaluateAsync(draft, ctx, tracking: false, cancellationToken)).Dto;
    }

    public async Task DeleteDraftAsync(long id, CancellationToken cancellationToken = default)
    {
        var ctx = await ContextAsync(cancellationToken);
        var draft = await LoadDraftAsync(id, ctx, tracking: true, cancellationToken);
        if (draft.ConfirmedInvoiceId is not null) throw new BusinessRuleException("A confirmed invoice cannot be deleted.");
        var wasPending = draft.IsPending;
        db.PosDrafts.Remove(draft);
        await db.SaveChangesAsync(cancellationToken);
        if (wasPending) await PendingChangedAsync(ctx, cancellationToken);
    }

    // ================================================================ pending invoices (plan 13)

    private const string PendingMessage = "This invoice is pending. Open it from Pending invoices first.";

    public async Task SavePendingAsync(long id, SavePendingRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var ctx = await ContextAsync(cancellationToken);
        await using var transaction = await locks.BeginAsync(cancellationToken);
        await locks.LockDraftAsync(id, cancellationToken);
        var draft = await LoadDraftAsync(id, ctx, tracking: true, cancellationToken);
        if (draft.ConfirmedInvoiceId is not null) throw new BusinessRuleException("This invoice is already confirmed.");
        if (draft.IsPending) return; // a repeated click
        if (draft.Version != request.Version)
            throw new ConflictException("This draft was changed in another window. Reload it.");
        // Q3: a customer and at least one item; the rest (payment details, stock, rate) is checked at Confirm.
        var errors = new Dictionary<string, string[]>();
        if (draft.CustomerId is null) errors["Customer"] = ["Choose the customer before saving the invoice."];
        if (!draft.Lines.Any(l => l.Quantity + l.BonusQuantity > 0)) errors["Lines"] = ["Add at least one item before saving the invoice."];
        if (errors.Count > 0) throw new ValidationException(errors);

        draft.PendingAtUtc = clock.GetUtcNow().UtcDateTime;
        draft.PendingByUserId = ctx.UserId;
        draft.UpdatedAtUtc = draft.PendingAtUtc.Value;
        draft.Version++;
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PendingInvoiceDto>> GetPendingAsync(CancellationToken cancellationToken = default)
    {
        RequireUser();
        var drafts = await db.PosDrafts.AsNoTracking().Include(d => d.Lines)
            .Where(d => d.PendingAtUtc != null && d.ConfirmedInvoiceId == null).OrderBy(d => d.PendingAtUtc).ToListAsync(cancellationToken);
        var productIds = drafts.SelectMany(d => d.Lines).Select(l => l.ProductId).Distinct().ToList();
        var prices = await db.Products.AsNoTracking().Where(p => productIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.RetailPriceSdg, cancellationToken);
        var customerIds = drafts.Where(d => d.CustomerId != null).Select(d => d.CustomerId!.Value).Distinct().ToList();
        var names = await db.Customers.AsNoTracking().Where(c => customerIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);
        var userIds = drafts.Select(d => d.PendingByUserId ?? d.OwnerUserId).Distinct().ToList();
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.FullName, cancellationToken);
        return [.. drafts.Select(d =>
        {
            // Today's prices (Q4): a line without a typed price follows the product.
            var lines = d.Lines.Select(l => (l.Quantity, l.PriceOverridden ? l.UnitPriceSdg : prices.GetValueOrDefault(l.ProductId)));
            var subtotal = lines.Sum(l => SalesMath.LineTotal(l.Quantity, l.Item2));
            var net = subtotal - SalesMath.Discount(subtotal, (DiscountTypeDto)d.DiscountType, d.DiscountValue);
            return new PendingInvoiceDto(d.Id, d.CustomerId is { } c ? names.GetValueOrDefault(c) : null, d.Lines.Count, net,
                users.GetValueOrDefault(d.PendingByUserId ?? d.OwnerUserId), d.PendingAtUtc!.Value);
        })];
    }

    public async Task<DraftDto> TakePendingAsync(long id, CancellationToken cancellationToken = default)
    {
        var ctx = await ContextAsync(cancellationToken);
        await using (var transaction = await locks.BeginAsync(cancellationToken))
        {
            // Locked, so two users taking the same invoice at once cannot both get it.
            await locks.LockDraftAsync(id, cancellationToken);
            var draft = await LoadDraftAsync(id, ctx, tracking: true, cancellationToken);
            if (draft.ConfirmedInvoiceId is not null) throw new BusinessRuleException("This invoice is already confirmed.");
            if (!draft.IsPending) throw new ConflictException("Another user has already opened this invoice.");
            draft.PendingAtUtc = null;
            draft.PendingByUserId = null;
            draft.OwnerUserId = ctx.UserId;
            draft.UpdatedAtUtc = clock.GetUtcNow().UtcDateTime;
            draft.Version++;
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        }
        await PendingChangedAsync(ctx, cancellationToken);
        return await GetDraftAsync(id, cancellationToken);
    }

    /// <summary>A pending invoice left the list: close the reminders that are no longer true (plan 13).</summary>
    private async Task PendingChangedAsync(UserContext ctx, CancellationToken cancellationToken)
    {
        await PendingInvoiceAlerts.CloseDoneAsync(db, notifications, new InventoryClock(db, clock).DayStartUtc(ctx.Today), cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    // ================================================================ confirmation

    public async Task<SalesInvoiceDto> ConfirmAsync(long id, ConfirmDraftRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var ctx = await ContextAsync(cancellationToken);
        long invoiceId;
        await using (var transaction = await locks.BeginAsync(cancellationToken))
        {
            // 1. The draft row is locked: a second Confirm (double click, retry, second PC) waits here, then sees it confirmed.
            await locks.LockDraftAsync(id, cancellationToken);
            var draft = await LoadDraftAsync(id, ctx, tracking: true, cancellationToken);
            if (draft.ConfirmedInvoiceId is { } done)
                return await GetInvoiceAsync(done, cancellationToken);
            if (draft.IsPending) throw new BusinessRuleException(PendingMessage);
            if (draft.Version != request.Version)
                throw new ConflictException("This draft was changed after you looked at it. Check it and confirm again.");

            // 2–3. Lock the products (id order) so stock is read and changed by one invoice at a time, then check everything.
            await locks.LockProductsAsync([.. draft.Lines.Select(l => l.ProductId).Distinct()], cancellationToken);
            var eval = await EvaluateAsync(draft, ctx, tracking: true, cancellationToken);
            var blocking = eval.Dto.Warnings.Where(w => w.Blocking).Select(w => w.Message).ToList();
            if (blocking.Count > 0) throw new BusinessRuleException(string.Join(Environment.NewLine, blocking));
            var rate = ctx.Rate!.Value;
            var totals = eval.Dto.Totals;
            var customerId = draft.CustomerId!.Value;

            // 4. The next number of this year (row lock: no duplicates, no gaps).
            var now = clock.GetUtcNow().UtcDateTime;
            var year = ctx.Today.Year;
            var number = await new NumberSequences(db, locks).NextAsync(NumberSequence.SalesInvoice(year), cancellationToken);
            var invoiceNo = $"INV-{year.ToString(CultureInfo.InvariantCulture)}-{number.ToString("D6", CultureInfo.InvariantCulture)}";

            await locks.LockCustomersAsync([customerId], cancellationToken);
            var customer = await db.Customers.FirstAsync(c => c.Id == customerId, cancellationToken);
            var balanceBefore = customer.BalanceSdg;

            // 5. Invoice, lines (one per batch used), payments, stock.
            var invoice = new SalesInvoice
            {
                InvoiceNo = invoiceNo, DraftId = draft.Id, ConfirmedAtUtc = now, CustomerId = customerId, CashierUserId = ctx.UserId,
                ExchangeRate = rate, SubtotalSdg = totals.SubtotalSdg, DiscountType = draft.DiscountType, DiscountValue = draft.DiscountValue,
                DiscountSdg = totals.DiscountSdg, NetSdg = totals.NetSdg, NetUsd = totals.NetUsd, PaidSdg = totals.CountedPaidSdg,
                PaidUsd = SalesMath.ToUsd(totals.CountedPaidSdg, rate), RemainingSdg = totals.RemainingSdg, RemainingUsd = totals.RemainingUsd,
                ChangeSdg = totals.ChangeSdg, AmountInWords = ArabicAmountInWords.Sdg(totals.NetSdg), Notes = draft.Notes,
                CustomerBalanceBeforeSdg = balanceBefore,
            };
            var movements = new List<PendingMovement>();
            var lineNo = 0;
            foreach (var line in eval.Lines)
            {
                var quantityLeft = line.Draft.Quantity;
                var totalLeft = line.LineTotal;
                for (var u = 0; u < line.Uses.Count; u++)
                {
                    var (batch, pieces) = line.Uses[u];
                    var qty = Math.Min(pieces, quantityLeft);
                    quantityLeft -= qty;
                    var lineTotal = u == line.Uses.Count - 1 ? totalLeft : SalesMath.LineTotal(qty, line.UnitPrice);
                    totalLeft -= lineTotal;
                    invoice.Lines.Add(new SalesInvoiceLine
                    {
                        LineNo = ++lineNo, ProductId = line.Product.Id, ProductCode = line.Product.Code, ProductNameAr = line.Product.NameAr,
                        ProductNameEn = line.Product.NameEn, BatchId = batch.Id, BatchNo = batch.BatchNo, ExpiryDate = StockBatch.Shown(batch.ExpiryDate),
                        Quantity = qty, BonusQuantity = pieces - qty, UnitPriceSdg = line.UnitPrice, ListPriceSdg = line.Product.RetailPriceSdg,
                        LineTotalSdg = lineTotal, UnitCostSdg = batch.UnitCostSdg,
                    });
                    movements.Add(StockLedger.Change(batch, -pieces, StockMovementType.Sale, line.Product.NameAr));
                }
            }
            foreach (var p in draft.Payments)
            {
                var sdg = SalesMath.ToSdg((CurrencyDto)p.Currency, p.Amount, rate);
                invoice.Payments.Add(new SalesInvoicePayment
                {
                    LineNo = p.LineNo, Method = p.Method, Currency = p.Currency, Amount = p.Amount, ExchangeRate = rate, AmountSdg = sdg,
                    AmountUsd = p.Currency == Currency.Usd ? p.Amount : SalesMath.ToUsd(sdg, rate),
                    BankAccountId = p.BankAccountId ?? (p.Method == PaymentMethod.Cheque ? eval.DefaultDepositAccountId : null),
                    BankId = p.BankId, ChequeNo = p.ChequeNo, TransactionNo = p.TransactionNo, ChequeDate = p.ChequeDate, Notes = p.Notes,
                });
            }
            db.SalesInvoices.Add(invoice);
            await db.SaveChangesAsync(cancellationToken);
            new StockLedger(db, user, clock).Post(movements, StockDocumentType, invoice.Id, invoiceNo);

            // Money: dollars into the USD cash box; SDG cash minus the change (always given in SDG, client 2026-12-19) into the SDG box;
            // transfers into their accounts; cheques recorded as Pending (plan 12 §3b).
            var description = $"{invoiceNo} - {customer.Name}";
            var cashIn = totals.CashSdg - totals.ChangeSdg;
            var usdCash = invoice.Payments.Where(p => p.Method == PaymentMethod.Cash && p.Currency == Currency.Usd).ToList();
            await treasuryLedger.PostAsync(new TreasuryPosting(TreasuryAccountKind.CashBox, CashBox.UsdId, TreasuryMovementType.SaleCash, invoice.Id,
                invoiceNo, Currency.Usd, usdCash.Sum(p => p.Amount), description), cancellationToken);
            await treasuryLedger.PostAsync(new TreasuryPosting(TreasuryAccountKind.CashBox, CashBox.MainId, TreasuryMovementType.SaleCash, invoice.Id,
                invoiceNo, Currency.Sdg, cashIn - usdCash.Sum(p => p.AmountSdg), description), cancellationToken);
            decimal transfersSdg = 0;
            foreach (var group in invoice.Payments.Where(p => p.Method == PaymentMethod.BankTransfer).GroupBy(p => p.BankAccountId!.Value))
            {
                transfersSdg += group.Sum(p => p.AmountSdg);
                await treasuryLedger.PostAsync(new TreasuryPosting(TreasuryAccountKind.BankAccount, group.Key, TreasuryMovementType.SaleTransfer,
                    invoice.Id, invoiceNo, group.First().Currency, group.Sum(p => p.Amount), description), cancellationToken);
            }
            var cheques = new List<(SalesInvoicePayment Payment, IncomingCheque Cheque)>();
            foreach (var p in invoice.Payments.Where(p => p.Method == PaymentMethod.Cheque))
            {
                var cheque = new IncomingCheque
                {
                    BankId = p.BankId!.Value, ChequeNo = p.ChequeNo!, TransactionNo = p.TransactionNo!, Currency = p.Currency, Amount = p.Amount,
                    ExchangeRate = rate, AmountSdg = p.AmountSdg, AmountUsd = p.AmountUsd, ChequeDate = p.ChequeDate!.Value, CustomerId = customerId,
                    SalesInvoiceId = invoice.Id, SalesInvoicePaymentId = p.Id, DepositBankAccountId = p.BankAccountId, ReceivedAtUtc = now,
                    Notes = p.Notes,
                };
                db.IncomingCheques.Add(cheque);
                cheques.Add((p, cheque));
            }

            // Customer account: the invoice is a debit; cash and transfers are a credit; cheques count only when cleared (plan 04).
            if (totals.NetSdg > 0)
                await customerLedger.PostAsync(new CustomerPosting(customerId, CustomerEntryType.Invoice, invoice.Id, invoiceNo, now, totals.NetSdg, 0,
                    totals.NetUsd, rate, $"Invoice {invoiceNo}"), cancellationToken);
            var credit = cashIn + transfersSdg;
            if (credit > 0)
                await customerLedger.PostAsync(new CustomerPosting(customerId, CustomerEntryType.InvoicePayment, invoice.Id, invoiceNo, now, 0, credit,
                    SalesMath.ToUsd(credit, rate), rate, $"Payment on invoice {invoiceNo}"), cancellationToken);
            invoice.CustomerBalanceAfterSdg = customer.BalanceSdg;

            draft.ConfirmedInvoiceId = invoice.Id;
            draft.Version++;
            draft.UpdatedAtUtc = now;
            await db.SaveChangesAsync(cancellationToken);
            foreach (var (payment, cheque) in cheques) payment.IncomingChequeId = cheque.Id;
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            invoiceId = invoice.Id;
        }
        return await GetInvoiceAsync(invoiceId, cancellationToken);
    }

    // ================================================================ invoices

    public async Task<SalesTodaySummaryDto> GetTodaySummaryAsync(CancellationToken cancellationToken = default)
    {
        var userId = RequireUser();
        var today = Today();
        var from = DayStartUtc(today);
        var to = DayStartUtc(today.AddDays(1));
        var invoices = db.SalesInvoices.AsNoTracking().Where(i => i.ConfirmedAtUtc >= from && i.ConfirmedAtUtc < to);
        // Plan 14 (Q8): today's returns too; without view-all, the ones the user made.
        var returns = db.SalesReturns.AsNoTracking().Where(r => r.ReturnedAtUtc >= from && r.ReturnedAtUtc < to);
        if (!await CanSeeAllInvoicesAsync(cancellationToken))
        {
            invoices = invoices.Where(i => i.CashierUserId == userId);
            returns = returns.Where(r => r.UserId == userId);
        }
        var cash = invoices.Where(i => i.RemainingSdg <= 0);
        var credit = invoices.Where(i => i.RemainingSdg > 0);
        var cashCount = await cash.CountAsync(cancellationToken);
        var cashNet = await cash.SumAsync(i => (decimal?)i.NetSdg, cancellationToken) ?? 0;
        var creditCount = await credit.CountAsync(cancellationToken);
        var creditNet = await credit.SumAsync(i => (decimal?)i.NetSdg, cancellationToken) ?? 0;
        var returnCount = await returns.CountAsync(cancellationToken);
        var returnValue = await returns.SumAsync(r => (decimal?)r.ValueSdg, cancellationToken) ?? 0;
        return new SalesTodaySummaryDto(cashCount + creditCount, cashCount, cashNet, creditCount, creditNet, returnCount, returnValue);
    }

    public async Task<PagedResult<SalesInvoiceListItemDto>> SearchInvoicesAsync(SalesInvoiceQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var userId = RequireUser();
        var invoices = db.SalesInvoices.AsNoTracking();
        if (!await CanSeeAllInvoicesAsync(cancellationToken)) invoices = invoices.Where(i => i.CashierUserId == userId);
        if (query.CustomerId is { } customerId) invoices = invoices.Where(i => i.CustomerId == customerId);
        if (query.From is { } from) { var f = DayStartUtc(from); invoices = invoices.Where(i => i.ConfirmedAtUtc >= f); }
        if (query.To is { } to) { var t = DayStartUtc(to.AddDays(1)); invoices = invoices.Where(i => i.ConfirmedAtUtc < t); }
        var rows = from i in invoices
                   join c in db.Customers on i.CustomerId equals c.Id
                   join u in db.Users on i.CashierUserId equals u.Id
                   select new { i, c.Code, c.Name, c.Mobile, Cashier = u.FullName };
        if (Clean(query.Search) is { } s)
            rows = rows.Where(x => x.i.InvoiceNo.Contains(s) || x.Name.Contains(s) || x.Code == s || (x.Mobile != null && x.Mobile.Contains(s)));
        var total = await rows.CountAsync(cancellationToken);
        var page = await rows.OrderByDescending(x => x.i.ConfirmedAtUtc).ThenByDescending(x => x.i.Id).Skip(query.Skip).Take(query.Take)
            .ToListAsync(cancellationToken);
        return new PagedResult<SalesInvoiceListItemDto>([.. page.Select(x => new SalesInvoiceListItemDto(x.i.Id, x.i.InvoiceNo, x.i.ConfirmedAtUtc,
            x.Code, x.Name, x.Cashier, x.i.NetSdg, x.i.PaidSdg, x.i.RemainingSdg))], query.Page, query.Take, total);
    }

    public async Task<SalesInvoiceDto> GetInvoiceAsync(long id, CancellationToken cancellationToken = default)
    {
        var invoice = await db.SalesInvoices.AsNoTracking().Include(i => i.Lines).Include(i => i.Payments)
            .FirstOrDefaultAsync(i => i.Id == id, cancellationToken) ?? throw new NotFoundException("Invoice", id);
        await EnsureCanSeeAsync(invoice, cancellationToken);
        var customer = await db.Customers.AsNoTracking().FirstAsync(c => c.Id == invoice.CustomerId, cancellationToken);
        var cashier = await db.Users.AsNoTracking().Where(u => u.Id == invoice.CashierUserId).Select(u => u.FullName).FirstOrDefaultAsync(cancellationToken);
        var accountIds = invoice.Payments.Where(p => p.BankAccountId != null).Select(p => p.BankAccountId!.Value).Distinct().ToList();
        var accounts = await db.BankAccounts.AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Display, cancellationToken);
        var bankIds = invoice.Payments.Where(p => p.BankId != null).Select(p => p.BankId!.Value).Distinct().ToList();
        var banks = await db.Banks.AsNoTracking().Where(b => bankIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, b => b.NameAr, cancellationToken);
        var chequeIds = invoice.Payments.Where(p => p.IncomingChequeId != null).Select(p => p.IncomingChequeId!.Value).ToList();
        var statuses = await db.IncomingCheques.AsNoTracking().Where(c => chequeIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Status, cancellationToken);
        return new SalesInvoiceDto(invoice.Id, invoice.InvoiceNo, invoice.ConfirmedAtUtc, customer.Id, customer.Code, customer.Name, customer.Mobile,
            cashier, invoice.ExchangeRate, invoice.SubtotalSdg, (DiscountTypeDto)invoice.DiscountType, invoice.DiscountValue, invoice.DiscountSdg,
            invoice.NetSdg, invoice.NetUsd, invoice.PaidSdg, invoice.PaidUsd, invoice.RemainingSdg, invoice.RemainingUsd, invoice.ChangeSdg,
            invoice.AmountInWords, invoice.Notes, invoice.CustomerBalanceBeforeSdg, invoice.CustomerBalanceAfterSdg, invoice.PrintCount,
            [.. invoice.Lines.OrderBy(l => l.LineNo).Select(l => new InvoiceLineDto(l.LineNo, l.ProductId, l.ProductCode, l.ProductNameAr,
                l.ProductNameEn, l.BatchNo, l.ExpiryDate, l.Quantity, l.BonusQuantity, l.UnitPriceSdg, l.LineTotalSdg))],
            [.. invoice.Payments.OrderBy(p => p.LineNo).Select(p => new InvoicePaymentDto(p.LineNo, (PaymentMethodDto)p.Method,
                (CurrencyDto)p.Currency, p.Amount, p.ExchangeRate, p.AmountSdg, p.AmountUsd,
                p.BankAccountId is { } a ? accounts.GetValueOrDefault(a) : null, p.BankId is { } b ? banks.GetValueOrDefault(b) : null,
                p.ChequeNo, p.TransactionNo, p.ChequeDate,
                p.IncomingChequeId is { } c && statuses.TryGetValue(c, out var st) ? (ChequeStatusDto)st : null, p.Notes))]);
    }

    public async Task<InvoicePrintDto> PrintAsync(long id, bool preview, CancellationToken cancellationToken = default)
    {
        var invoice = await db.SalesInvoices.FirstOrDefaultAsync(i => i.Id == id, cancellationToken) ?? throw new NotFoundException("Invoice", id);
        await EnsureCanSeeAsync(invoice, cancellationToken);
        var isCopy = invoice.PrintCount > 0;
        if (!preview)
        {
            if (isCopy && !await permissions.HasAsync(Permissions.Sales.Reprint, cancellationToken))
                throw new ForbiddenException("This invoice was already printed. Reprinting needs the 'Reprint invoices' permission.");
            invoice.PrintCount++;
            await db.SaveChangesAsync(cancellationToken);
        }

        var profile = await db.CompanyProfiles.AsNoTracking().Include(p => p.Phones).Include(p => p.Locations).FirstOrDefaultAsync(cancellationToken);
        var logo = await db.CompanyLogos.AsNoTracking().Select(l => l.Content).FirstOrDefaultAsync(cancellationToken);
        var header = new PrintHeaderDto(profile?.Name ?? "", profile?.AdditionalInfo,
            [.. (profile?.Phones ?? []).OrderBy(p => p.SortOrder).Select(p => string.IsNullOrEmpty(p.Label) ? p.Number : $"{p.Label}: {p.Number}")],
            [.. (profile?.Locations ?? []).OrderBy(l => l.SortOrder).Select(l => string.IsNullOrEmpty(l.Label) ? l.Address : $"{l.Label}: {l.Address}")],
            logo);
        return new InvoicePrintDto(await GetInvoiceAsync(id, cancellationToken), header, isCopy);
    }

    // ================================================================ evaluation (shared by Get / Save / Confirm)

    private sealed record EvaluatedLine(PosDraftLine Draft, Product Product, decimal UnitPrice, decimal LineTotal, List<(StockBatch Batch, int Pieces)> Uses);

    private sealed record Evaluation(DraftDto Dto, List<EvaluatedLine> Lines, long? DefaultDepositAccountId);

    /// <summary>
    /// Prices, batch allocation (B1), totals (SalesMath) and every check of plan 10 §5. Blocking warnings stop the confirmation;
    /// the others are shown to the cashier.
    /// </summary>
    private async Task<Evaluation> EvaluateAsync(PosDraft draft, UserContext ctx, bool tracking, CancellationToken cancellationToken)
    {
        var warnings = new List<DraftWarningDto>();
        // The code + arguments let the desktop show the warning in the user's language (resource "Pos.Warn.<code>"); the message is the fallback.
        void Block(DraftWarningKind kind, int? line, string code, string message, params string[] args) =>
            warnings.Add(new DraftWarningDto(kind, line, message, true, code, args));
        void Warn(DraftWarningKind kind, int? line, string code, string message, params string[] args) =>
            warnings.Add(new DraftWarningDto(kind, line, message, false, code, args));
        static string N(decimal value) => value.ToString("N2", CultureInfo.InvariantCulture);
        static string I(int value) => value.ToString(CultureInfo.InvariantCulture);

        var productIds = draft.Lines.Select(l => l.ProductId).Distinct().ToList();
        var products = await Query(db.Products, tracking).Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, cancellationToken);
        // Only batches with stock are read (a product may have hundreds of old, empty batches). A chosen batch that has been
        // emptied since (sold on another invoice) is simply not found: the line falls back to the automatic choice.
        var batches = await Query(db.StockBatches, tracking)
            .Where(b => productIds.Contains(b.ProductId) && b.QuantityOnHand > 0)
            .ToListAsync(cancellationToken);
        var left = batches.ToDictionary(b => b.Id, b => b.QuantityOnHand);

        var lines = new List<EvaluatedLine>();
        var lineDtos = new List<DraftLineDto>();
        foreach (var l in draft.Lines.OrderBy(x => x.LineNo))
        {
            if (!products.TryGetValue(l.ProductId, out var product))
            {
                Block(DraftWarningKind.Other, l.LineNo, "ProductMissing", $"Line {l.LineNo}: the product no longer exists. Remove the line.", I(l.LineNo));
                continue;
            }
            if (!product.IsActive) Block(DraftWarningKind.Other, l.LineNo, "ProductDisabled", $"{product.NameAr} is disabled and cannot be sold.", product.NameAr);
            var price = l.PriceOverridden ? l.UnitPriceSdg : product.RetailPriceSdg;
            if (l.PriceOverridden && price != product.RetailPriceSdg && !ctx.CanChangePrice)
                Block(DraftWarningKind.Other, l.LineNo, "NoChangePrice", $"{product.NameAr}: you may not change the selling price.", product.NameAr);
            if (l.BonusQuantity > 0 && !ctx.CanGiveBonus)
                Block(DraftWarningKind.Other, l.LineNo, "NoBonus", $"{product.NameAr}: you may not give bonus items.", product.NameAr);

            // B1: the chosen batch first, then the batches that are not expired, earliest expiry first.
            var own = batches.Where(b => b.ProductId == product.Id).ToList();
            bool IsExpired(StockBatch b) => b.HasExpiry && b.ExpiryDate < ctx.Today;
            var order = new List<StockBatch>();
            var chosenBatch = l.BatchId is { } chosenId ? own.FirstOrDefault(b => b.Id == chosenId) : null;
            if (chosenBatch is not null) order.Add(chosenBatch);
            order.AddRange(own.Where(b => !order.Contains(b) && !IsExpired(b))
                .OrderBy(b => b.ExpiryDate).ThenBy(b => b.Id));
            var need = l.Quantity + l.BonusQuantity;
            var uses = new List<(StockBatch, int)>();
            foreach (var b in order)
            {
                if (need == 0) break;
                var take = Math.Min(need, left[b.Id]);
                if (take <= 0) continue;
                left[b.Id] -= take;
                need -= take;
                uses.Add((b, take));
            }
            var expiredLeft = own.Where(b => IsExpired(b) && b != chosenBatch).Sum(b => left[b.Id]);
            if (need > 0)
            {
                Block(DraftWarningKind.NotEnoughStock, l.LineNo, "NotEnoughStock",
                    $"Not enough stock of {product.NameAr}: requested {l.Quantity + l.BonusQuantity}, available {l.Quantity + l.BonusQuantity - need}.",
                    product.NameAr, I(l.Quantity + l.BonusQuantity), I(l.Quantity + l.BonusQuantity - need));
                // The rest exists but is expired: say so, otherwise "available 0" next to "100 in stock" makes no sense.
                if (expiredLeft > 0)
                    Warn(DraftWarningKind.ExpiredBatch, l.LineNo, "OnlyExpiredLeft",
                        $"{product.NameAr}: {expiredLeft} more pieces are in expired batches. To sell them anyway, choose the batch on the line.",
                        product.NameAr, I(expiredLeft));
            }
            foreach (var (b, _) in uses.Where(u => u.Item1.HasExpiry && u.Item1.ExpiryDate < ctx.Today))
                Warn(DraftWarningKind.ExpiredBatch, l.LineNo, "ExpiredBatch",
                    $"{product.NameAr}: batch {StockLedger.DisplayBatch(b)} expired on {b.ExpiryDate:yyyy-MM-dd}.",
                    product.NameAr, StockLedger.DisplayBatch(b), b.ExpiryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

            var lineTotal = SalesMath.LineTotal(l.Quantity, price);
            var evaluated = new EvaluatedLine(l, product, price, lineTotal, uses);
            lines.Add(evaluated);
            lineDtos.Add(new DraftLineDto(l.LineNo, product.Id, product.Code, product.NameAr, product.NameEn, product.RetailPriceSdg, price,
                l.PriceOverridden, l.Quantity, l.BonusQuantity, chosenBatch?.Id, lineTotal, own.Where(b => !IsExpired(b)).Sum(b => b.QuantityOnHand),
                [.. uses.Select(u => new BatchUseDto(u.Item1.Id, u.Item1.BatchNo, StockBatch.Shown(u.Item1.ExpiryDate), u.Item2,
                    IsExpired(u.Item1)))], need, own.Where(IsExpired).Sum(b => b.QuantityOnHand)));
        }

        var payments = draft.Payments.OrderBy(p => p.LineNo).ToList();
        var totals = SalesMath.Compute(lines.Select(l => (l.Draft.Quantity, l.UnitPrice)), (DiscountTypeDto)draft.DiscountType, draft.DiscountValue,
            payments.Select(p => ((PaymentMethodDto)p.Method, (CurrencyDto)p.Currency, p.Amount)), ctx.Rate);

        // P7b: below cost, including the invoice discount and the free (bonus) pieces.
        var share = totals.SubtotalSdg > 0 ? totals.NetSdg / totals.SubtotalSdg : 0;
        foreach (var l in lines.Where(l => l.Draft.Quantity > 0 && l.Uses.Count > 0))
        {
            var cost = l.Uses.Sum(u => u.Pieces * u.Batch.UnitCostSdg);
            if (l.LineTotal * share < cost - 0.005m)
                Warn(DraftWarningKind.BelowCost, l.Draft.LineNo, "BelowCost", $"{l.Product.NameAr} is sold below its cost.", l.Product.NameAr);
        }

        // Discount (P7).
        if (totals.DiscountSdg > 0 && !ctx.CanDiscount)
            Block(DraftWarningKind.DiscountTooHigh, null, "NoDiscount", "You may not give a discount.");
        else if (totals.DiscountPercent > ctx.MaxDiscountPercent + 0.0001m)
            Block(DraftWarningKind.DiscountTooHigh, null, "DiscountTooHigh",
                $"The discount ({totals.DiscountPercent:0.##}%) is above your limit of {ctx.MaxDiscountPercent:0.##}%.",
                totals.DiscountPercent.ToString("0.##", CultureInfo.InvariantCulture), ctx.MaxDiscountPercent.ToString("0.##", CultureInfo.InvariantCulture));

        // Customer.
        CustomerLookupDto? customer = null;
        var isCashCustomer = false;
        if (draft.CustomerId is not { } customerId)
            Block(DraftWarningKind.Other, null, "NoCustomer", "Choose the customer.");
        else
        {
            customer = await customers.GetLookupAsync(customerId, cancellationToken);
            isCashCustomer = await db.Customers.AsNoTracking().AnyAsync(c => c.Id == customerId && c.IsCashCustomer, cancellationToken);
            if (customer is null) Block(DraftWarningKind.Other, null, "CustomerMissing", "The customer no longer exists. Choose another one.");
            else if (!customer.IsActive) Block(DraftWarningKind.Other, null, "CustomerInactive", $"The customer {customer.Name} is inactive.", customer.Name);
            else if (customer.Overdue is { } o)
                Warn(DraftWarningKind.OverdueCustomer, null, "Overdue",
                    $"{customer.Name} has an overdue debt of {o.AmountSdg:N2} SDG, unpaid for {o.Days} days.", customer.Name, N(o.AmountSdg), I(o.Days));
            if (isCashCustomer && totals.RemainingSdg > 0)
                Block(DraftWarningKind.Other, null, "CashCustomerMustPay", "The cash customer must pay the full amount (no debt on a walk-in sale).");
        }

        // Payments.
        if (ctx.Rate is null) Block(DraftWarningKind.NoRate, null, "NoRate", "No exchange rate has been set. Set today's rate first.");
        var accountIds = payments.Where(p => p.BankAccountId != null).Select(p => p.BankAccountId!.Value).Distinct().ToList();
        var accounts = await db.BankAccounts.AsNoTracking().Where(a => accountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, cancellationToken);
        var bankIds = payments.Where(p => p.BankId != null).Select(p => p.BankId!.Value).Distinct().ToList();
        var banks = await db.Banks.AsNoTracking().Where(b => bankIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, cancellationToken);
        var seenCheques = new HashSet<(long, string)>();
        foreach (var p in payments)
        {
            var n = p.LineNo;
            if (p.Amount <= 0) Block(DraftWarningKind.Other, null, "PaymentAmount", $"Payment {n}: enter an amount above zero.", I(n));
            if (p.Method == PaymentMethod.BankTransfer)
            {
                if (p.BankAccountId is not { } a || !accounts.TryGetValue(a, out var account) || !account.IsActive)
                    Block(DraftWarningKind.Other, null, "TransferAccount", $"Payment {n}: choose an active bank account for the transfer.", I(n));
                else if (account.Currency != p.Currency)
                    Block(DraftWarningKind.Other, null, "TransferCurrency", $"Payment {n}: the account {account.Display} receives {account.Currency} only.",
                        I(n), account.Display, account.Currency.ToString());
                if (p.TransactionNo is null) Block(DraftWarningKind.Other, null, "TransferReference", $"Payment {n}: enter the transfer's transaction number.", I(n));
            }
            else if (p.Method == PaymentMethod.Cheque)
            {
                if (p.BankId is not { } b || !banks.TryGetValue(b, out var bank) || !bank.IsActive)
                    Block(DraftWarningKind.Other, null, "ChequeBank", $"Payment {n}: choose the cheque's bank.", I(n));
                if (p.ChequeNo is null || p.TransactionNo is null || p.ChequeDate is null)
                    Block(DraftWarningKind.Other, null, "ChequeDetails", $"Payment {n}: enter the cheque number, transaction number and cheque date.", I(n));
                if (p.BankAccountId is { } d && (!accounts.TryGetValue(d, out var deposit) || !deposit.IsActive))
                    Block(DraftWarningKind.Other, null, "DepositAccount", $"Payment {n}: choose an active deposit account.", I(n));
                if (p.BankId is { } bankId && p.ChequeNo is { } chequeNo)
                {
                    if (!seenCheques.Add((bankId, chequeNo)))
                        Block(DraftWarningKind.Other, null, "ChequeTwice", $"Payment {n}: cheque {chequeNo} is entered twice.", I(n), chequeNo);
                    var existing = await (from c in db.IncomingCheques.AsNoTracking()
                                          join cu in db.Customers on c.CustomerId equals cu.Id
                                          join i in db.SalesInvoices on c.SalesInvoiceId equals (long?)i.Id into inv
                                          from i in inv.DefaultIfEmpty()
                                          where c.BankId == bankId && c.ChequeNo == chequeNo
                                          select new { cu.Name, InvoiceNo = i != null ? i.InvoiceNo : null }).FirstOrDefaultAsync(cancellationToken);
                    if (existing is not null)
                        Block(DraftWarningKind.Other, null, "ChequeExists",
                            $"Payment {n}: cheque {chequeNo} of this bank is already recorded (customer {existing.Name}{(existing.InvoiceNo is null ? "" : ", invoice " + existing.InvoiceNo)}).",
                            I(n), chequeNo, existing.Name, existing.InvoiceNo ?? "-");
                }
            }
        }
        if (totals.ExcessNonCashSdg > 0)
            Block(DraftWarningKind.Other, null, "ExcessNonCash",
                $"The payments are {totals.ExcessNonCashSdg:N2} SDG above the total and that part is not cash: change can only be given from cash.",
                N(totals.ExcessNonCashSdg));
        if (lines.Count == 0) Block(DraftWarningKind.Other, null, "NoLines", "Add at least one item.");

        var owner = await db.Users.AsNoTracking().Where(u => u.Id == draft.OwnerUserId).Select(u => u.FullName).FirstOrDefaultAsync(cancellationToken);
        var defaultDeposit = await db.BankAccounts.AsNoTracking().Where(a => a.IsActive).OrderByDescending(a => a.Id).Select(a => (long?)a.Id)
            .FirstOrDefaultAsync(cancellationToken);
        var dto = new DraftDto(draft.Id, draft.OwnerUserId, owner, customer, (DiscountTypeDto)draft.DiscountType, draft.DiscountValue, draft.Notes,
            lineDtos,
            [.. payments.Select(p => new DraftPaymentInput((PaymentMethodDto)p.Method, (CurrencyDto)p.Currency, p.Amount, p.BankAccountId, p.BankId,
                p.ChequeNo, p.TransactionNo, p.ChequeDate, p.Notes))],
            totals, ctx.Rate, ArabicAmountInWords.Sdg(totals.NetSdg), warnings, draft.ConfirmedInvoiceId, draft.UpdatedAtUtc, draft.Version);
        return new Evaluation(dto, lines, defaultDeposit);
    }

    // ================================================================ helpers

    private static void ValidateShape(SaveDraftRequest r)
    {
        var errors = new Dictionary<string, string[]>();
        if (r.Lines.Count > MaxLines) errors["Lines"] = [$"An invoice can have at most {MaxLines} lines."];
        if (r.Lines.Any(l => l.Quantity < 0 || l.BonusQuantity < 0 || l.Quantity > MaxQuantity || l.BonusQuantity > MaxQuantity))
            errors["Quantity"] = ["Quantities must be whole numbers of 0 or more."];
        if (r.Lines.Any(l => l.Quantity + l.BonusQuantity == 0)) errors["Quantity"] = ["Each line needs a quantity or a bonus."];
        if (r.Lines.Any(l => l.UnitPriceSdg < 0 || l.UnitPriceSdg > Product.MaxPrice)) errors["Price"] = ["Enter a valid price."];
        if (r.DiscountValue < 0 || (r.DiscountType == DiscountTypeDto.Percent && r.DiscountValue > 100))
            errors["Discount"] = ["Enter a discount of 0 or more (at most 100%)."];
        if (!Enum.IsDefined(r.DiscountType)) errors["DiscountType"] = ["Unknown discount type."];
        if (r.Payments.Count > MaxPayments) errors["Payments"] = [$"An invoice can have at most {MaxPayments} payments."];
        if (r.Payments.Any(p => !Enum.IsDefined(p.Method) || !Enum.IsDefined(p.Currency) || p.Amount < 0 || p.Amount > 1_000_000_000_000m))
            errors["Payments"] = ["Enter valid payments."];
        if (r.Payments.Any(p => p.ChequeNo?.Trim().Length > PosDraftPayment.ReferenceMaxLength || p.TransactionNo?.Trim().Length > PosDraftPayment.ReferenceMaxLength
                                || p.Notes?.Trim().Length > PosDraftPayment.NotesMaxLength))
            errors["Payments"] = ["A payment reference or note is too long."];
        if (r.Notes?.Trim().Length > PosDraft.NotesMaxLength) errors["Notes"] = ["The notes are too long."];
        if (errors.Count > 0) throw new ValidationException(errors);
    }

    private async Task<PosDraft> LoadDraftAsync(long id, UserContext ctx, bool tracking, CancellationToken cancellationToken)
    {
        var draft = await Query(db.PosDrafts, tracking).Include(d => d.Lines).Include(d => d.Payments)
            .FirstOrDefaultAsync(d => d.Id == id, cancellationToken) ?? throw new NotFoundException("Draft", id);
        // A pending invoice belongs to every POS user (plan 13 Q1): they may see, take or delete it.
        if (draft.OwnerUserId != ctx.UserId && !ctx.IsAdmin && !draft.IsPending) throw new ForbiddenException("This draft belongs to another user.");
        return draft;
    }

    private async Task<UserContext> ContextAsync(CancellationToken cancellationToken)
    {
        var userId = RequireUser();
        var isAdmin = await permissions.IsAdministratorAsync(cancellationToken);
        var maxPercent = isAdmin ? 100m
            : await db.UserRoles.AsNoTracking().Where(ur => ur.UserId == userId).Select(ur => (decimal?)ur.Role.MaxDiscountPercent)
                .MaxAsync(cancellationToken) ?? 0;
        var now = clock.GetUtcNow().UtcDateTime;
        var rate = await db.ExchangeRates.AsNoTracking().Where(r => r.EffectiveFromUtc <= now)
            .OrderByDescending(r => r.EffectiveFromUtc).ThenByDescending(r => r.Id).Select(r => (decimal?)r.SdgPerUsd).FirstOrDefaultAsync(cancellationToken);
        var canDiscount = await permissions.HasAsync(Permissions.Sales.Discount, cancellationToken);
        return new UserContext(userId, isAdmin, canDiscount ? Math.Clamp(maxPercent, 0, 100) : 0, canDiscount,
            await permissions.HasAsync(Permissions.Sales.ChangePrice, cancellationToken), await permissions.HasAsync(Permissions.Sales.Bonus, cancellationToken),
            rate, Today());
    }

    private async Task<bool> CanSeeAllInvoicesAsync(CancellationToken cancellationToken) =>
        await permissions.HasAsync(Permissions.Sales.ViewAll, cancellationToken)
        || await permissions.HasAsync(Permissions.Customers.Statement, cancellationToken);

    private async Task EnsureCanSeeAsync(SalesInvoice invoice, CancellationToken cancellationToken)
    {
        if (invoice.CashierUserId != user.UserId && !await CanSeeAllInvoicesAsync(cancellationToken))
            throw new ForbiddenException("You may see only your own invoices.");
    }

    private long RequireUser() => user.UserId ?? throw new ForbiddenException("Sign in first.");

    private static IQueryable<T> Query<T>(DbSet<T> set, bool tracking) where T : class => tracking ? set : set.AsNoTracking();

    private DateOnly Today() => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(clock.GetUtcNow().UtcDateTime, clock.LocalTimeZone));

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
