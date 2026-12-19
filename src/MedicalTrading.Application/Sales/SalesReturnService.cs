using System.Globalization;
using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Application.Customers;
using MedicalTrading.Application.Inventory;
using MedicalTrading.Application.Treasury;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Domain.Common;
using MedicalTrading.Domain.Customers;
using MedicalTrading.Domain.Inventory;
using MedicalTrading.Domain.Sales;
using MedicalTrading.Domain.Treasury;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Sales;

/// <summary>Sales returns (plan 14, R24). Every method needs <c>sales.returns</c> (checked by the controller).</summary>
public interface ISalesReturnService
{
    /// <summary>The invoice with what can still come back. <paramref name="invoiceNo"/> is the full number, or only its digits for this year.</summary>
    Task<ReturnInvoiceDto> GetInvoiceForReturnAsync(string invoiceNo, CancellationToken cancellationToken = default);

    /// <summary>Stock back into the batches, the debt lowered first, the rest refunded in cash; all in one transaction.</summary>
    Task<SalesReturnDto> CreateAsync(CreateSalesReturnRequest request, CancellationToken cancellationToken = default);

    Task<SalesReturnDto> GetAsync(long id, CancellationToken cancellationToken = default);
    Task<PagedResult<SalesReturnListItemDto>> SearchAsync(SalesReturnQuery query, CancellationToken cancellationToken = default);

    /// <summary>The return voucher. A real print is counted; from the second one on it is a copy («نسخة»).</summary>
    Task<ReturnPrintDto> PrintAsync(long id, bool preview, CancellationToken cancellationToken = default);
}

internal sealed class SalesReturnService(
    IApplicationDbContext db,
    IDbLocks locks,
    ICurrentUser user,
    ICustomerLedger customerLedger,
    ITreasuryLedger treasuryLedger,
    RateBook rates,
    TimeProvider clock) : ISalesReturnService
{
    public const string StockDocumentType = "SalesReturn";
    public const int MaxLines = 300;

    // ================================================================ the invoice to return from

    public async Task<ReturnInvoiceDto> GetInvoiceForReturnAsync(string invoiceNo, CancellationToken cancellationToken = default)
    {
        RequireUser();
        var invoice = await FindInvoiceAsync(invoiceNo, cancellationToken)
            ?? throw new NotFoundException("Sales invoice", invoiceNo?.Trim() ?? "");
        return await InvoiceDtoAsync(invoice, cancellationToken);
    }

    private async Task<SalesInvoice?> FindInvoiceAsync(string? invoiceNo, CancellationToken cancellationToken)
    {
        var text = invoiceNo?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(text)) return null;
        // Only digits: this year's invoice with that number (the printed number is INV-2026-000015).
        if (text.All(char.IsAsciiDigit) && long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            text = $"INV-{rates.Today.Year.ToString(CultureInfo.InvariantCulture)}-{n.ToString("D6", CultureInfo.InvariantCulture)}";
        return await db.SalesInvoices.AsNoTracking().Include(i => i.Lines).FirstOrDefaultAsync(i => i.InvoiceNo == text, cancellationToken);
    }

    private async Task<ReturnInvoiceDto> InvoiceDtoAsync(SalesInvoice invoice, CancellationToken cancellationToken)
    {
        var customer = await db.Customers.AsNoTracking().Where(c => c.Id == invoice.CustomerId)
            .Select(c => new { c.Code, c.Name, c.IsCashCustomer }).FirstAsync(cancellationToken);
        var cashier = await db.Users.AsNoTracking().Where(u => u.Id == invoice.CashierUserId).Select(u => u.FullName).FirstOrDefaultAsync(cancellationToken);
        var returned = await ReturnedAsync(invoice.Id, cancellationToken);
        // Sorted after loading: MySQL cannot order by a member of the projected record.
        var returns = (await ListQuery(db.SalesReturns.AsNoTracking().Where(r => r.SalesInvoiceId == invoice.Id)).ToListAsync(cancellationToken))
            .OrderBy(x => x.ReturnedAtUtc).ThenBy(x => x.Id).ToList();
        var open = await OpenOnInvoiceAsync(invoice, cancellationToken);
        return new ReturnInvoiceDto(invoice.Id, invoice.InvoiceNo, invoice.ConfirmedAtUtc, customer.Code, customer.Name, customer.IsCashCustomer,
            cashier, invoice.ExchangeRate, invoice.SubtotalSdg, invoice.DiscountSdg, invoice.NetSdg, invoice.PaidSdg, open,
            returns.Sum(r => r.ValueSdg),
            [.. invoice.Lines.OrderBy(l => l.LineNo).Select(l =>
            {
                var (qty, bonus) = returned.TryGetValue(l.Id, out var r) ? r : (0, 0);
                return new ReturnInvoiceLineDto(l.Id, l.LineNo, l.ProductCode, l.ProductNameAr, l.BatchNo, l.ExpiryDate, l.Quantity, l.BonusQuantity,
                    qty, bonus, l.UnitPriceSdg, l.LineTotalSdg);
            })],
            returns);
    }

    /// <summary>Pieces already returned per invoice line (paid, bonus).</summary>
    private async Task<Dictionary<long, (int Quantity, int Bonus)>> ReturnedAsync(long invoiceId, CancellationToken cancellationToken) =>
        (await (from l in db.SalesReturnLines.AsNoTracking()
                join r in db.SalesReturns.AsNoTracking() on l.SalesReturnId equals r.Id
                where r.SalesInvoiceId == invoiceId
                group l by l.SalesInvoiceLineId into g
                select new { g.Key, Quantity = g.Sum(x => x.Quantity), Bonus = g.Sum(x => x.BonusQuantity) }).ToListAsync(cancellationToken))
        .ToDictionary(x => x.Key, x => (x.Quantity, x.Bonus));

    /// <summary>What is still unpaid on this invoice today, from the customer's ledger (own payments first, then the oldest debts).</summary>
    private async Task<decimal> OpenOnInvoiceAsync(SalesInvoice invoice, CancellationToken cancellationToken)
    {
        var debts = await CustomerDebts.LoadAsync(db, [invoice.CustomerId], null, cancellationToken);
        return debts.TryGetValue(invoice.CustomerId, out var list) ? list.Where(d => d.SourceId == invoice.Id).Sum(d => d.OpenSdg) : 0;
    }

    // ================================================================ create

    public async Task<SalesReturnDto> CreateAsync(CreateSalesReturnRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var userId = RequireUser();
        if (await db.SalesReturns.AsNoTracking().Where(r => r.RequestId == request.RequestId).Select(r => (long?)r.Id).FirstOrDefaultAsync(cancellationToken)
            is { } already)
            return await GetAsync(already, cancellationToken);

        var reason = Clean(request.Reason);
        if (reason is { Length: > SalesReturn.ReasonMaxLength })
            throw new ValidationException("Reason", $"The reason can be at most {SalesReturn.ReasonMaxLength} characters.");
        var wanted = (request.Lines ?? []).Where(l => l.Quantity != 0 || l.BonusQuantity != 0).ToList();
        if (wanted.Count == 0) throw new ValidationException("Lines", "Choose at least one item and the quantity to return.");
        if (wanted.Count > MaxLines) throw new ValidationException("Lines", $"A return can have at most {MaxLines} lines.");
        if (wanted.Any(l => l.Quantity < 0 || l.BonusQuantity < 0)) throw new ValidationException("Lines", "Quantities cannot be negative.");
        if (wanted.Select(l => l.InvoiceLineId).Distinct().Count() != wanted.Count)
            throw new ValidationException("Lines", "Each invoice line can appear only once.");

        long returnId;
        await using (var transaction = await locks.BeginAsync(cancellationToken))
        {
            var invoice = await db.SalesInvoices.AsNoTracking().Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == request.SalesInvoiceId, cancellationToken)
                ?? throw new NotFoundException("Sales invoice", request.SalesInvoiceId);

            // One return of a customer at a time (their balance and this invoice's returned quantities), then the products (stock).
            await locks.LockCustomersAsync([invoice.CustomerId], cancellationToken);
            if (await db.SalesReturns.AsNoTracking().Where(r => r.RequestId == request.RequestId).Select(r => (long?)r.Id).FirstOrDefaultAsync(cancellationToken)
                is { } done)
                return await GetAsync(done, cancellationToken);

            var lines = invoice.Lines.ToDictionary(l => l.Id);
            var returned = await ReturnedAsync(invoice.Id, cancellationToken);
            foreach (var w in wanted)
            {
                if (!lines.TryGetValue(w.InvoiceLineId, out var line))
                    throw new ValidationException("Lines", "An item is not a line of this invoice. Open the invoice again.");
                var (qty, bonus) = returned.TryGetValue(line.Id, out var r) ? r : (0, 0);
                if (w.Quantity > line.Quantity - qty)
                    throw new BusinessRuleException($"{line.ProductNameAr}: at most {line.Quantity - qty} can be returned (sold {line.Quantity}, already returned {qty}).");
                if (w.BonusQuantity > line.BonusQuantity - bonus)
                    throw new BusinessRuleException($"{line.ProductNameAr}: at most {line.BonusQuantity - bonus} bonus pieces can be returned (given {line.BonusQuantity}, already returned {bonus}).");
            }
            await locks.LockProductsAsync([.. wanted.Select(w => lines[w.InvoiceLineId].ProductId).Distinct()], cancellationToken);

            // Value at the invoice's prices and rate (plan 14 §1.2); the return that empties the invoice takes what is left of the net.
            var empties = invoice.Lines.All(l =>
            {
                var (qty, bonus) = returned.TryGetValue(l.Id, out var r) ? r : (0, 0);
                var w = wanted.FirstOrDefault(x => x.InvoiceLineId == l.Id);
                return qty + (w?.Quantity ?? 0) >= l.Quantity && bonus + (w?.BonusQuantity ?? 0) >= l.BonusQuantity;
            });
            var returnedBefore = await db.SalesReturns.AsNoTracking().Where(r => r.SalesInvoiceId == invoice.Id).SumAsync(r => (decimal?)r.ValueSdg, cancellationToken) ?? 0;
            var values = wanted.Select(w => ReturnMath.LineValue(w.Quantity, lines[w.InvoiceLineId].UnitPriceSdg, invoice.SubtotalSdg, invoice.NetSdg)).ToList();
            var value = ReturnMath.Total(values, empties, invoice.NetSdg, returnedBefore);
            var (debtReduced, refund) = ReturnMath.Split(value, await OpenOnInvoiceAsync(invoice, cancellationToken));

            // The refund leaves the SDG cash box, which may not go below zero (as for every cash-out).
            if (refund > 0)
            {
                await locks.LockCashBoxesAsync([CashBox.MainId], cancellationToken);
                var box = await db.CashBoxes.AsNoTracking().FirstAsync(b => b.Id == CashBox.MainId, cancellationToken);
                if (box.Balance < refund)
                    throw new BusinessRuleException($"The SDG cash box has only {box.Balance:N2} SDG; it cannot refund {refund:N2} SDG.");
            }

            var now = clock.GetUtcNow().UtcDateTime;
            var year = rates.Today.Year;
            var number = await new NumberSequences(db, locks).NextAsync(NumberSequence.SalesReturn(year), cancellationToken);
            var returnNo = $"RET-{year.ToString(CultureInfo.InvariantCulture)}-{number.ToString("D6", CultureInfo.InvariantCulture)}";
            var salesReturn = new SalesReturn
            {
                ReturnNo = returnNo, SalesInvoiceId = invoice.Id, CustomerId = invoice.CustomerId, ReturnedAtUtc = now, UserId = userId, Reason = reason,
                ExchangeRate = invoice.ExchangeRate, ValueSdg = value, ValueUsd = SalesMath.ToUsd(value, invoice.ExchangeRate),
                DebtReducedSdg = debtReduced, RefundSdg = refund, RequestId = request.RequestId,
            };
            var lineNo = 0;
            foreach (var (w, lineValue) in wanted.Zip(values))
            {
                var line = lines[w.InvoiceLineId];
                salesReturn.Lines.Add(new SalesReturnLine
                {
                    LineNo = ++lineNo, SalesInvoiceLineId = line.Id, ProductId = line.ProductId, BatchId = line.BatchId, Quantity = w.Quantity,
                    BonusQuantity = w.BonusQuantity, UnitPriceSdg = line.UnitPriceSdg, ValueSdg = lineValue, UnitCostSdg = line.UnitCostSdg,
                });
            }
            db.SalesReturns.Add(salesReturn);
            await db.SaveChangesAsync(cancellationToken);

            // Stock back into the batch each line was sold from, at the cost it left at.
            var movements = new List<PendingMovement>();
            foreach (var l in salesReturn.Lines)
            {
                var batch = await db.StockBatches.FirstAsync(b => b.Id == l.BatchId, cancellationToken);
                movements.Add(StockLedger.Receive(batch, l.Quantity + l.BonusQuantity, l.UnitCostSdg, StockMovementType.SaleReturn));
            }
            new StockLedger(db, user, clock).Post(movements, StockDocumentType, salesReturn.Id, returnNo);

            // Customer account: the whole value as a credit tied to the invoice; the part paid back in cash as a debit (plan 14 §1.4).
            if (value > 0)
                await customerLedger.PostAsync(new CustomerPosting(invoice.CustomerId, CustomerEntryType.Return, salesReturn.Id, returnNo, now, 0, value,
                    salesReturn.ValueUsd, invoice.ExchangeRate, $"Return {returnNo} of invoice {invoice.InvoiceNo}"), cancellationToken);
            if (refund > 0)
            {
                await customerLedger.PostAsync(new CustomerPosting(invoice.CustomerId, CustomerEntryType.Refund, salesReturn.Id, returnNo, now, refund, 0,
                    SalesMath.ToUsd(refund, invoice.ExchangeRate), invoice.ExchangeRate, $"Cash refunded for return {returnNo}"), cancellationToken);
                var customerName = await db.Customers.AsNoTracking().Where(c => c.Id == invoice.CustomerId).Select(c => c.Name).FirstAsync(cancellationToken);
                await treasuryLedger.PostAsync(new TreasuryPosting(TreasuryAccountKind.CashBox, CashBox.MainId, TreasuryMovementType.SaleReturnRefund,
                    salesReturn.Id, returnNo, Currency.Sdg, -refund, $"{returnNo} ({invoice.InvoiceNo}) - {customerName}"), cancellationToken);
            }
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            returnId = salesReturn.Id;
        }
        return await GetAsync(returnId, cancellationToken);
    }

    // ================================================================ read, print

    public async Task<SalesReturnDto> GetAsync(long id, CancellationToken cancellationToken = default)
    {
        RequireUser();
        var r = await db.SalesReturns.AsNoTracking().Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, cancellationToken)
            ?? throw new NotFoundException("Sales return", id);
        return await ToDtoAsync(r, cancellationToken);
    }

    private async Task<SalesReturnDto> ToDtoAsync(SalesReturn r, CancellationToken cancellationToken)
    {
        var invoice = await db.SalesInvoices.AsNoTracking().Where(i => i.Id == r.SalesInvoiceId)
            .Select(i => new { i.InvoiceNo, i.ConfirmedAtUtc }).FirstAsync(cancellationToken);
        var customer = await db.Customers.AsNoTracking().Where(c => c.Id == r.CustomerId).Select(c => new { c.Code, c.Name }).FirstAsync(cancellationToken);
        var userName = await db.Users.AsNoTracking().Where(u => u.Id == r.UserId).Select(u => u.FullName).FirstOrDefaultAsync(cancellationToken);
        var lineIds = r.Lines.Select(l => l.SalesInvoiceLineId).ToList();
        var invoiceLines = await db.SalesInvoiceLines.AsNoTracking().Where(l => lineIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, cancellationToken);
        return new SalesReturnDto(r.Id, r.ReturnNo, r.ReturnedAtUtc, r.SalesInvoiceId, invoice.InvoiceNo, invoice.ConfirmedAtUtc, customer.Code,
            customer.Name, userName, r.Reason, r.ExchangeRate, r.ValueSdg, r.ValueUsd, r.DebtReducedSdg, r.RefundSdg, r.PrintCount,
            [.. r.Lines.OrderBy(l => l.LineNo).Select(l =>
            {
                var il = invoiceLines[l.SalesInvoiceLineId];
                return new SalesReturnLineDto(l.LineNo, il.ProductCode, il.ProductNameAr, il.BatchNo, il.ExpiryDate, l.Quantity, l.BonusQuantity,
                    l.UnitPriceSdg, l.ValueSdg);
            })]);
    }

    public async Task<PagedResult<SalesReturnListItemDto>> SearchAsync(SalesReturnQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        RequireUser();
        var returns = db.SalesReturns.AsNoTracking();
        if (query.From is { } from) { var f = rates.DayStartUtc(from); returns = returns.Where(r => r.ReturnedAtUtc >= f); }
        if (query.To is { } to) { var t = rates.DayStartUtc(to.AddDays(1)); returns = returns.Where(r => r.ReturnedAtUtc < t); }
        var rows = from r in returns
                   join i in db.SalesInvoices on r.SalesInvoiceId equals i.Id
                   join c in db.Customers on r.CustomerId equals c.Id
                   select new { r, i.InvoiceNo, c.Code, c.Name };
        if (Clean(query.Search) is { } s)
            rows = rows.Where(x => x.r.ReturnNo.Contains(s) || x.InvoiceNo.Contains(s) || x.Name.Contains(s) || x.Code == s);
        var total = await rows.CountAsync(cancellationToken);
        var ids = await rows.OrderByDescending(x => x.r.ReturnedAtUtc).ThenByDescending(x => x.r.Id).Skip(query.Skip).Take(query.Take)
            .Select(x => x.r.Id).ToListAsync(cancellationToken);
        var items = await ListQuery(db.SalesReturns.AsNoTracking().Where(r => ids.Contains(r.Id))).ToListAsync(cancellationToken);
        return new PagedResult<SalesReturnListItemDto>([.. items.OrderByDescending(x => x.ReturnedAtUtc).ThenByDescending(x => x.Id)], query.Page,
            query.Take, total);
    }

    private IQueryable<SalesReturnListItemDto> ListQuery(IQueryable<SalesReturn> returns) =>
        from r in returns
        join i in db.SalesInvoices on r.SalesInvoiceId equals i.Id
        join c in db.Customers on r.CustomerId equals c.Id
        join u in db.Users on r.UserId equals u.Id into users
        from u in users.DefaultIfEmpty()
        select new SalesReturnListItemDto(r.Id, r.ReturnNo, r.ReturnedAtUtc, r.SalesInvoiceId, i.InvoiceNo, c.Name, u == null ? null : u.FullName,
            r.ValueSdg, r.DebtReducedSdg, r.RefundSdg);

    public async Task<ReturnPrintDto> PrintAsync(long id, bool preview, CancellationToken cancellationToken = default)
    {
        RequireUser();
        var r = await db.SalesReturns.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id, cancellationToken)
            ?? throw new NotFoundException("Sales return", id);
        var isCopy = r.PrintCount > 0;
        if (!preview)
        {
            r.PrintCount++;
            await db.SaveChangesAsync(cancellationToken);
        }
        return new ReturnPrintDto(await ToDtoAsync(r, cancellationToken), await PrintHeaders.LoadAsync(db, cancellationToken), isCopy);
    }

    private long RequireUser() => user.UserId ?? throw new ForbiddenException("Sign in first.");

    private static string? Clean(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }
}
