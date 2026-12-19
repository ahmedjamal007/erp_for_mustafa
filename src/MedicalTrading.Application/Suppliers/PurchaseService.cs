using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Application.Inventory;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Contracts.Suppliers;
using MedicalTrading.Contracts.Treasury;
using MedicalTrading.Domain.Common;
using MedicalTrading.Domain.Inventory;
using MedicalTrading.Domain.Sales;
using MedicalTrading.Domain.Suppliers;
using MedicalTrading.Domain.Treasury;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Suppliers;

public interface IPurchaseService
{
    Task<IReadOnlyList<PurchaseProductDto>> SearchProductsAsync(string? q, CancellationToken cancellationToken = default);

    /// <summary>The rate in force on an invoice date (plan 12 §4.2): the live summary and paying at once use it.</summary>
    Task<PurchaseRateDto> GetRateAsync(DateOnly date, CancellationToken cancellationToken = default);

    /// <summary>Posts the invoice (stock in, supplier balance up) and the money paid with it. A repeated RequestId returns the first one.</summary>
    Task<PurchaseInvoiceDto> CreateAsync(SavePurchaseInvoiceRequest request, CancellationToken cancellationToken = default);

    /// <summary>Only while none of its pieces left their batches (A5).</summary>
    Task<PurchaseInvoiceDto> UpdateAsync(long id, SavePurchaseInvoiceRequest request, CancellationToken cancellationToken = default);

    Task<PurchaseInvoiceDto> CancelAsync(long id, CancelPurchaseInvoiceRequest request, CancellationToken cancellationToken = default);
    Task<PurchaseInvoiceDto> GetAsync(long id, CancellationToken cancellationToken = default);
    Task<PagedResult<PurchaseInvoiceListItemDto>> SearchAsync(PurchaseInvoiceQuery query, CancellationToken cancellationToken = default);

    Task<PurchaseAttachmentDto> AddAttachmentAsync(long invoiceId, UploadAttachmentRequest request, CancellationToken cancellationToken = default);
    Task<AttachmentContentDto> GetAttachmentAsync(long id, CancellationToken cancellationToken = default);
    Task DeleteAttachmentAsync(long id, CancellationToken cancellationToken = default);
}

internal sealed class PurchaseService(
    IApplicationDbContext db,
    IDbLocks locks,
    ICurrentUser user,
    IPermissionChecker permissions,
    ISupplierLedger ledger,
    SupplierAccounts accounts,
    RateBook rates,
    TimeProvider clock) : IPurchaseService
{
    public const int MaxLines = 500;
    public const int MaxQuantity = 10_000_000;
    public const string StockDocumentType = "PurchaseInvoice";
    private static readonly string[] AllowedTypes = ["application/pdf", "image/jpeg", "image/png"];

    // ------------------------------------------------------------ products

    public async Task<PurchaseRateDto> GetRateAsync(DateOnly date, CancellationToken cancellationToken = default) =>
        new(date, await rates.RateOnAsync(date > rates.Today ? rates.Today : date, cancellationToken));

    public async Task<IReadOnlyList<PurchaseProductDto>> SearchProductsAsync(string? q, CancellationToken cancellationToken = default)
    {
        if (Text.Clean(q) is not { } search) return [];
        var rows = await db.Products.AsNoTracking()
            .Where(p => p.IsActive && (p.Code == search || p.Barcode == search || p.NameAr.Contains(search) || (p.NameEn != null && p.NameEn.Contains(search))))
            .OrderByDescending(p => p.Barcode == search || p.Code == search).ThenBy(p => p.NameAr).Take(30)
            .Select(p => new
            {
                p.Id, p.Code, p.Barcode, p.NameAr, p.NameEn, p.HasExpiry, p.RetailPriceSdg,
                LastCost = p.Batches.OrderByDescending(b => b.FirstReceivedAtUtc).ThenByDescending(b => b.Id).Select(b => (decimal?)b.UnitCostSdg).FirstOrDefault(),
                Stock = p.Batches.Sum(b => (int?)b.QuantityOnHand) ?? 0,
            }).ToListAsync(cancellationToken);
        return [.. rows.Select(p => new PurchaseProductDto(p.Id, p.Code, p.Barcode, p.NameAr, p.NameEn, p.HasExpiry, p.RetailPriceSdg, p.LastCost, p.Stock))];
    }

    // ------------------------------------------------------------ create

    public async Task<PurchaseInvoiceDto> CreateAsync(SavePurchaseInvoiceRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.RequestId == Guid.Empty) throw new ValidationException("RequestId", "A request id is required.");
        if (await db.PurchaseInvoices.Where(i => i.RequestId == request.RequestId).Select(i => (long?)i.Id).FirstOrDefaultAsync(cancellationToken)
            is { } existing)
            return await GetAsync(existing, cancellationToken);

        long id;
        await using (var transaction = await locks.BeginAsync(cancellationToken))
        {
            await locks.LockSuppliersAsync([request.SupplierId], cancellationToken);
            // The same request sent twice at once: the second waits for the lock, then finds the first.
            if (await db.PurchaseInvoices.Where(i => i.RequestId == request.RequestId).Select(i => (long?)i.Id).FirstOrDefaultAsync(cancellationToken)
                is { } saved)
                return await GetAsync(saved, cancellationToken);
            var supplier = await db.Suppliers.FirstOrDefaultAsync(s => s.Id == request.SupplierId, cancellationToken)
                ?? throw new ValidationException("SupplierId", "Choose the supplier.");
            if (!supplier.IsActive) throw new BusinessRuleException($"The supplier {supplier.Name} is inactive.");
            var errors = new Errors();
            var lines = await ValidateAsync(request, supplier, null, errors, cancellationToken);
            var payments = request.Payments ?? [];
            if (payments.Count > 0 && !await permissions.HasAsync(Permissions.Suppliers.Pay, cancellationToken)
                && !await permissions.IsAdministratorAsync(cancellationToken))
                throw new ForbiddenException("Paying the supplier needs the 'Pay suppliers' permission. Save the invoice on credit.");
            if (payments.Count > 0) await accounts.ValidatePartsAsync(payments, errors, cancellationToken);
            errors.ThrowIfAny();
            var rate = await RateAsync(request, cancellationToken);

            var invoice = new PurchaseInvoice
            {
                InvoiceNo = await accounts.NumberAsync(NumberSequence.PurchaseInvoice(rates.Today.Year), "PUR", rates.Today.Year, cancellationToken),
                SupplierId = supplier.Id,
                SupplierInvoiceNo = Text.Clean(request.SupplierInvoiceNo)!,
                RequestId = request.RequestId,
            };
            await locks.LockProductsAsync([.. lines.Select(l => l.Product.Id).Distinct()], cancellationToken);
            var movements = await FillAsync(invoice, request, supplier, lines, rate, cancellationToken);
            db.PurchaseInvoices.Add(invoice);
            await db.SaveChangesAsync(cancellationToken);
            await PostStockAsync(invoice, movements, cancellationToken);

            if (invoice.TotalSdg > 0)
                await ledger.PostAsync(new SupplierPosting(supplier.Id, SupplierEntryType.Invoice, invoice.Id, invoice.InvoiceNo,
                    rates.MomentOf(invoice.InvoiceDate), 0, invoice.TotalSdg, UsdOf(invoice), invoice.ExchangeRate,
                    $"Invoice {invoice.SupplierInvoiceNo} ({invoice.InvoiceNo})"), cancellationToken);
            await db.SaveChangesAsync(cancellationToken);

            // Money paid with the invoice settles it first (then the oldest; the rest stays as credit). It is valued at the invoice's rate
            // (plan 12 §4.3, Q9): a back-dated invoice paid at once uses the rate of its date.
            if (payments.Count > 0)
            {
                var payRate = invoice.ExchangeRate > 0 ? invoice.ExchangeRate : await rates.RateOnAsync(rates.Today, cancellationToken);
                var value = payments.Sum(p => p.Currency == CurrencyDto.Sdg ? p.Amount : RateBook.Round2(p.Amount * (payRate ?? 0)));
                var onThis = invoice.Currency == Currency.Sdg ? Math.Min(invoice.Remaining, value)
                    : payRate is > 0 ? Math.Min(invoice.Remaining, RateBook.Floor2(value / payRate.Value)) : 0;
                await accounts.PayAsync(supplier, rates.Today, $"Paid with {invoice.InvoiceNo}", payments,
                    onThis > 0 ? [new AllocationInput(invoice.Id, onThis)] : [], Guid.NewGuid(), invoice.Id, cancellationToken, payRate);
                await db.SaveChangesAsync(cancellationToken);
            }
            await accounts.ApplyCreditAsync(supplier.Id, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            id = invoice.Id;
        }
        return await GetAsync(id, cancellationToken);
    }

    // ------------------------------------------------------------ edit, cancel (A5)

    public async Task<PurchaseInvoiceDto> UpdateAsync(long id, SavePurchaseInvoiceRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using (var transaction = await locks.BeginAsync(cancellationToken))
        {
            var supplierId = await db.PurchaseInvoices.Where(i => i.Id == id).Select(i => (long?)i.SupplierId).FirstOrDefaultAsync(cancellationToken)
                ?? throw new NotFoundException("Purchase invoice", id);
            await locks.LockSuppliersAsync([supplierId], cancellationToken);
            var invoice = await db.PurchaseInvoices.Include(i => i.Lines).FirstAsync(i => i.Id == id, cancellationToken);
            await EnsureEditableAsync(invoice, request.Version, cancellationToken);
            if (request.SupplierId != invoice.SupplierId)
                throw new BusinessRuleException("The supplier of an invoice cannot be changed. Cancel it and enter it for the right supplier.");
            var supplier = await db.Suppliers.FirstAsync(s => s.Id == invoice.SupplierId, cancellationToken);
            var settled = invoice.Paid > 0;
            if (settled && (Currency)request.Currency != invoice.Currency)
                throw new BusinessRuleException("Payments already settle this invoice: its currency cannot change.");

            var errors = new Errors();
            var lines = await ValidateAsync(request, supplier, invoice.Id, errors, cancellationToken);
            errors.ThrowIfAny();
            // With payments on it, the invoice keeps its rate (what was settled was booked at that rate).
            var rate = settled ? invoice.ExchangeRate : await RateAsync(request, cancellationToken);

            var productIds = lines.Select(l => l.Product.Id).Concat(invoice.Lines.Select(l => l.ProductId)).Distinct().ToList();
            await locks.LockProductsAsync(productIds, cancellationToken);
            var reverse = await ReverseStockAsync(invoice, cancellationToken);
            var oldTotalSdg = invoice.TotalSdg;
            db.PurchaseInvoiceLines.RemoveRange(invoice.Lines);
            invoice.Lines.Clear();
            var movements = await FillAsync(invoice, request, supplier, lines, rate, cancellationToken);
            if (invoice.Total < invoice.Paid)
                throw new BusinessRuleException($"{invoice.Paid:N2} is already paid on this invoice; its total cannot be lower.");
            await db.SaveChangesAsync(cancellationToken);
            await PostStockAsync(invoice, [.. reverse, .. movements], cancellationToken);

            var difference = invoice.TotalSdg - oldTotalSdg;
            if (difference != 0)
                await ledger.PostAsync(new SupplierPosting(invoice.SupplierId, SupplierEntryType.InvoiceChanged, invoice.Id, invoice.InvoiceNo, rates.UtcNow,
                    difference < 0 ? -difference : 0, difference > 0 ? difference : 0, RateBook.Usd(Math.Abs(difference), invoice.ExchangeRate) ?? 0,
                    invoice.ExchangeRate, $"Invoice {invoice.InvoiceNo} changed"), cancellationToken);
            if (invoice.Paid >= invoice.Total && invoice.Total > 0)
                invoice.Paid = invoice.Total;
            await db.SaveChangesAsync(cancellationToken);
            await accounts.ApplyCreditAsync(invoice.SupplierId, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        }
        return await GetAsync(id, cancellationToken);
    }

    public async Task<PurchaseInvoiceDto> CancelAsync(long id, CancelPurchaseInvoiceRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using (var transaction = await locks.BeginAsync(cancellationToken))
        {
            var supplierId = await db.PurchaseInvoices.Where(i => i.Id == id).Select(i => (long?)i.SupplierId).FirstOrDefaultAsync(cancellationToken)
                ?? throw new NotFoundException("Purchase invoice", id);
            await locks.LockSuppliersAsync([supplierId], cancellationToken);
            var invoice = await db.PurchaseInvoices.Include(i => i.Lines).FirstAsync(i => i.Id == id, cancellationToken);
            await EnsureEditableAsync(invoice, request.Version, cancellationToken);
            await locks.LockProductsAsync([.. invoice.Lines.Select(l => l.ProductId).Distinct()], cancellationToken);

            var reverse = await ReverseStockAsync(invoice, cancellationToken);
            await PostStockAsync(invoice, reverse, cancellationToken);
            if (invoice.TotalSdg > 0)
                await ledger.PostAsync(new SupplierPosting(invoice.SupplierId, SupplierEntryType.InvoiceCancelled, invoice.Id, invoice.InvoiceNo, rates.UtcNow,
                    invoice.TotalSdg, 0, UsdOf(invoice), invoice.ExchangeRate,
                    $"Invoice {invoice.InvoiceNo} cancelled" + (Text.Clean(request.Reason) is { } r ? $": {r}" : "")), cancellationToken);
            await accounts.ReleaseAllocationsAsync(invoice, cancellationToken);
            invoice.Status = PurchaseInvoiceStatus.Cancelled;
            if (Text.Clean(request.Reason) is { } reason)
            {
                var notes = invoice.Notes is null ? $"Cancelled: {reason}" : $"{invoice.Notes} | Cancelled: {reason}";
                invoice.Notes = notes.Length > PurchaseInvoice.NotesMaxLength ? notes[..PurchaseInvoice.NotesMaxLength] : notes;
            }
            await db.SaveChangesAsync(cancellationToken);
            await accounts.ApplyCreditAsync(invoice.SupplierId, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        }
        return await GetAsync(id, cancellationToken);
    }

    private async Task EnsureEditableAsync(PurchaseInvoice invoice, int version, CancellationToken cancellationToken)
    {
        if (invoice.Version != version) throw new ConflictException("This invoice was changed by someone else. Reload it and try again.");
        if (await LockedReasonAsync(invoice, cancellationToken) is { } reason) throw new BusinessRuleException(reason);
    }

    /// <summary>A5: null while none of the invoice's pieces has left its batches since it was posted.</summary>
    private async Task<string?> LockedReasonAsync(PurchaseInvoice invoice, CancellationToken cancellationToken)
    {
        if (invoice.Status == PurchaseInvoiceStatus.Cancelled) return "This invoice is cancelled.";
        var first = await db.StockMovements.Where(m => m.DocumentType == StockDocumentType && m.DocumentId == invoice.Id)
            .MinAsync(m => (long?)m.Id, cancellationToken);
        if (first is null) return null;
        var batchIds = await db.PurchaseInvoiceLines.Where(l => l.PurchaseInvoiceId == invoice.Id).Select(l => l.BatchId).Distinct().ToListAsync(cancellationToken);
        var used = await db.StockMovements.AsNoTracking()
            .Where(m => batchIds.Contains(m.BatchId) && m.Id > first && m.Quantity < 0
                        && !(m.DocumentType == StockDocumentType && m.DocumentId == invoice.Id))
            .OrderBy(m => m.Id).Select(m => m.DocumentNumber).Distinct().Take(3).ToListAsync(cancellationToken);
        return used.Count == 0 ? null
            : $"Some of its pieces have already been sold or moved ({string.Join(", ", used)}). Use a purchase return instead.";
    }

    // ------------------------------------------------------------ lines, stock

    private sealed record Line(Product Product, string BatchNo, DateOnly Expiry, int Quantity, int Bonus, decimal UnitPrice, decimal? NewRetail);

    private async Task<List<Line>> ValidateAsync(SavePurchaseInvoiceRequest request, Supplier supplier, long? exceptId, Errors errors,
        CancellationToken cancellationToken)
    {
        var supplierNo = Text.Clean(request.SupplierInvoiceNo);
        if (supplierNo is null) errors.Add("SupplierInvoiceNo", "Enter the supplier's invoice number.");
        else if (supplierNo.Length > PurchaseInvoice.SupplierInvoiceNoMaxLength) errors.Add("SupplierInvoiceNo", "The supplier's invoice number is too long.");
        // P3: the same paper invoice cannot be entered twice.
        else if (await db.PurchaseInvoices.AnyAsync(i => i.SupplierId == supplier.Id && i.SupplierInvoiceNo == supplierNo
                     && i.Status == PurchaseInvoiceStatus.Posted && i.Id != exceptId, cancellationToken))
            errors.Add("SupplierInvoiceNo", $"Invoice {supplierNo} of {supplier.Name} is already entered.");
        // P4: the date on the supplier's paper; never in the future.
        if (request.InvoiceDate > rates.Today) errors.Add("InvoiceDate", "The invoice date cannot be in the future.");
        if (request.DueDate is { } due && due < request.InvoiceDate) errors.Add("DueDate", "The due date cannot be before the invoice date.");
        if (!Enum.IsDefined(request.Currency)) errors.Add("Currency", "Choose the currency.");
        if (!Enum.IsDefined(request.DiscountType)) errors.Add("DiscountType", "Unknown discount type.");
        if (request.DiscountValue < 0 || (request.DiscountType == DiscountTypeDto.Percent && request.DiscountValue > 100))
            errors.Add("Discount", "Enter a discount of 0 or more (at most 100%).");
        if (Text.Clean(request.Notes)?.Length > PurchaseInvoice.NotesMaxLength) errors.Add("Notes", "The notes are too long.");
        var input = request.Lines ?? [];
        if (input.Count == 0) errors.Add("Lines", "Add at least one item.");
        if (input.Count > MaxLines) errors.Add("Lines", $"An invoice can have at most {MaxLines} lines.");
        var mayChangePrice = input.Any(l => l.NewRetailPriceSdg != null)
            && (await permissions.HasAsync(Permissions.Inventory.ProductsManage, cancellationToken) || await permissions.IsAdministratorAsync(cancellationToken));

        var productIds = input.Select(l => l.ProductId).Distinct().ToList();
        var products = await db.Products.Where(p => productIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, cancellationToken);
        var lines = new List<Line>();
        for (var i = 0; i < input.Count; i++)
        {
            var l = input[i];
            var at = $"Line {i + 1}";
            if (!products.TryGetValue(l.ProductId, out var product)) { errors.Add("Lines", $"{at}: the product was not found."); continue; }
            if (!product.IsActive) errors.Add("Lines", $"{at}: {product.NameAr} is disabled.");
            var batchNo = Text.Clean(l.BatchNo) ?? "";
            if (batchNo.Length > StockBatch.BatchNoMaxLength) errors.Add("Lines", $"{at}: the batch number is too long.");
            if (product.HasExpiry && l.ExpiryDate is null) errors.Add("Lines", $"{at}: enter the expiry date of {product.NameAr}.");
            if (!product.HasExpiry && l.ExpiryDate is not null) errors.Add("Lines", $"{at}: {product.NameAr} has no expiry date.");
            if (l.Quantity < 0 || l.BonusQuantity < 0 || l.Quantity + l.BonusQuantity <= 0 || l.Quantity + l.BonusQuantity > MaxQuantity)
                errors.Add("Lines", $"{at}: enter the quantity (and the free pieces, if any).");
            if (l.UnitPrice < 0 || l.UnitPrice > Product.MaxPrice || decimal.Round(l.UnitPrice, 4) != l.UnitPrice)
                errors.Add("Lines", $"{at}: enter a valid price (at most 4 decimal places).");
            if (l.NewRetailPriceSdg is { } retail)
            {
                if (retail < 0 || retail > Product.MaxPrice || decimal.Round(retail, 2) != retail) errors.Add("Lines", $"{at}: enter a valid selling price.");
                else if (!mayChangePrice && retail != product.RetailPriceSdg)
                    errors.Add("Lines", $"{at}: you may not change selling prices (needs the products permission).");
            }
            lines.Add(new Line(product, batchNo, l.ExpiryDate ?? StockBatch.NoExpiry, l.Quantity, l.BonusQuantity, l.UnitPrice,
                l.NewRetailPriceSdg is { } p && p != product.RetailPriceSdg ? p : null));
        }
        return lines;
    }

    private async Task<decimal> RateAsync(SavePurchaseInvoiceRequest request, CancellationToken cancellationToken)
    {
        var rate = await rates.RateOnAsync(request.InvoiceDate, cancellationToken);
        if (request.Currency == CurrencyDto.Usd && rate is not > 0)
            throw new BusinessRuleException($"No exchange rate is set for {request.InvoiceDate:yyyy-MM-dd}. Set the rate first.");
        return rate ?? 0;
    }

    /// <summary>Fills the invoice header and lines; receives the stock (batches are created or found). Movements are posted after saving.</summary>
    private async Task<List<PendingMovement>> FillAsync(PurchaseInvoice invoice, SavePurchaseInvoiceRequest request, Supplier supplier, List<Line> lines,
        decimal rate, CancellationToken cancellationToken)
    {
        var currency = (Currency)request.Currency;
        invoice.InvoiceDate = request.InvoiceDate;
        invoice.DueDate = request.DueDate ?? request.InvoiceDate.AddDays(supplier.PaymentTermsDays);
        invoice.Currency = currency;
        invoice.ExchangeRate = rate;
        invoice.Notes = Text.Clean(request.Notes);
        invoice.SupplierInvoiceNo = Text.Clean(request.SupplierInvoiceNo)!;
        invoice.Subtotal = lines.Sum(l => RateBook.Round2(l.Quantity * l.UnitPrice));
        invoice.DiscountType = (DiscountType)request.DiscountType;
        invoice.DiscountValue = request.DiscountType == DiscountTypeDto.None ? 0 : request.DiscountValue;
        invoice.DiscountAmount = request.DiscountType switch
        {
            DiscountTypeDto.Amount => Math.Min(RateBook.Round2(request.DiscountValue), invoice.Subtotal),
            DiscountTypeDto.Percent => RateBook.Round2(invoice.Subtotal * request.DiscountValue / 100),
            _ => 0,
        };
        invoice.Total = invoice.Subtotal - invoice.DiscountAmount;
        invoice.TotalSdg = currency == Currency.Sdg ? invoice.Total : RateBook.Round2(invoice.Total * rate);
        // P6: the discount lowers the cost of the paid pieces in proportion; A6: free pieces cost 0.
        var keep = invoice.Subtotal > 0 ? invoice.Total / invoice.Subtotal : 1;
        var toSdg = currency == Currency.Sdg ? 1 : rate;

        // New batches are saved first, so every line can refer to its batch.
        var ledgerStock = new StockLedger(db, user, clock);
        var batches = new List<StockBatch>();
        foreach (var l in lines) batches.Add(await ledgerStock.GetOrCreateBatchAsync(l.Product.Id, l.BatchNo, l.Expiry, cancellationToken));
        if (batches.Any(b => b.Id == 0)) await db.SaveChangesAsync(cancellationToken);

        var movements = new List<PendingMovement>();
        var lineNo = 0;
        foreach (var (l, batch) in lines.Zip(batches))
        {
            var unitCost = decimal.Round(l.UnitPrice * keep * toSdg, 4);
            if (l.Quantity > 0) movements.Add(StockLedger.Receive(batch, l.Quantity, unitCost, StockMovementType.Purchase));
            if (l.Bonus > 0) movements.Add(StockLedger.Receive(batch, l.Bonus, 0, StockMovementType.Purchase));
            invoice.Lines.Add(new PurchaseInvoiceLine
            {
                LineNo = ++lineNo, ProductId = l.Product.Id, BatchId = batch.Id, BatchNo = l.BatchNo, ExpiryDate = l.Expiry, Quantity = l.Quantity, BonusQuantity = l.Bonus,
                UnitPrice = l.UnitPrice, LineTotal = RateBook.Round2(l.Quantity * l.UnitPrice), UnitCostSdg = unitCost, NewRetailPriceSdg = l.NewRetail,
            });
            // A7: the new selling price, with its history.
            if (l.NewRetail is { } retail && retail != l.Product.RetailPriceSdg)
            {
                db.ProductPriceChanges.Add(new ProductPriceChange
                {
                    ProductId = l.Product.Id, OldPriceSdg = l.Product.RetailPriceSdg, NewPriceSdg = retail,
                    Reason = $"Purchase invoice {invoice.InvoiceNo}",
                });
                l.Product.RetailPriceSdg = retail;
            }
        }
        return movements;
    }

    /// <summary>Writes the movements once the invoice has its id.</summary>
    private async Task PostStockAsync(PurchaseInvoice invoice, List<PendingMovement> movements, CancellationToken cancellationToken)
    {
        new StockLedger(db, user, clock).Post(movements, StockDocumentType, invoice.Id, invoice.InvoiceNo);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Takes back the stock the invoice brought in (edit / cancel).</summary>
    private async Task<List<PendingMovement>> ReverseStockAsync(PurchaseInvoice invoice, CancellationToken cancellationToken)
    {
        var batchIds = invoice.Lines.Select(l => l.BatchId).Distinct().ToList();
        var batches = await db.StockBatches.Include(b => b.Product).Where(b => batchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, cancellationToken);
        var movements = new List<PendingMovement>();
        foreach (var line in invoice.Lines)
        {
            var batch = batches[line.BatchId];
            if (line.BonusQuantity > 0)
                movements.Add(StockLedger.Unreceive(batch, line.BonusQuantity, 0, StockMovementType.Purchase, batch.Product!.NameAr));
            if (line.Quantity > 0)
                movements.Add(StockLedger.Unreceive(batch, line.Quantity, line.UnitCostSdg, StockMovementType.Purchase, batch.Product!.NameAr));
        }
        return movements;
    }

    private static decimal UsdOf(PurchaseInvoice invoice) =>
        invoice.Currency == Currency.Usd ? invoice.Total : RateBook.Usd(invoice.TotalSdg, invoice.ExchangeRate) ?? 0;

    // ------------------------------------------------------------ queries

    public async Task<PurchaseInvoiceDto> GetAsync(long id, CancellationToken cancellationToken = default)
    {
        var invoice = await db.PurchaseInvoices.AsNoTracking().Include(i => i.Lines).FirstOrDefaultAsync(i => i.Id == id, cancellationToken)
            ?? throw new NotFoundException("Purchase invoice", id);
        var supplier = await db.Suppliers.AsNoTracking().FirstAsync(s => s.Id == invoice.SupplierId, cancellationToken);
        var productIds = invoice.Lines.Select(l => l.ProductId).Distinct().ToList();
        var products = await db.Products.AsNoTracking().Where(p => productIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Code, p.NameAr, p.RetailPriceSdg, p.HasExpiry }).ToDictionaryAsync(p => p.Id, cancellationToken);
        var attachments = await (from a in db.PurchaseAttachments.AsNoTracking()
                                 where a.PurchaseInvoiceId == id
                                 join u in db.Users.IgnoreQueryFilters().AsNoTracking() on a.UploadedByUserId equals u.Id into users
                                 from u in users.DefaultIfEmpty()
                                 orderby a.Id
                                 select new PurchaseAttachmentDto(a.Id, a.FileName, a.ContentType, a.SizeBytes, a.UploadedAtUtc, u == null ? null : u.FullName))
            .ToListAsync(cancellationToken);
        var settlements = await (from a in db.SupplierPaymentAllocations.AsNoTracking()
                                 where a.PurchaseInvoiceId == id
                                 join p in db.SupplierPayments.AsNoTracking() on a.SupplierPaymentId equals p.Id
                                 orderby p.PaymentDate, p.Id
                                 select new InvoiceSettlementDto(p.Id, p.PaymentNo, p.PaymentDate, a.Amount)).ToListAsync(cancellationToken);
        var createdBy = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => u.Id == invoice.CreatedByUserId).Select(u => u.FullName)
            .FirstOrDefaultAsync(cancellationToken);
        var locked = await LockedReasonAsync(invoice, cancellationToken);
        return new PurchaseInvoiceDto(invoice.Id, invoice.InvoiceNo, supplier.Id, supplier.Code, supplier.Name, invoice.SupplierInvoiceNo, invoice.InvoiceDate,
            invoice.DueDate, (CurrencyDto)invoice.Currency, invoice.ExchangeRate, invoice.Subtotal, (DiscountTypeDto)invoice.DiscountType, invoice.DiscountValue,
            invoice.DiscountAmount, invoice.Total, invoice.TotalSdg, invoice.Paid, invoice.Remaining, (PurchaseInvoiceStatusDto)invoice.Status, invoice.Notes,
            invoice.CreatedAtUtc, createdBy, locked is null, locked,
            [.. invoice.Lines.OrderBy(l => l.LineNo).Select(l =>
            {
                var p = products[l.ProductId];
                return new PurchaseInvoiceLineDto(l.LineNo, l.ProductId, p.Code, p.NameAr, l.BatchId, l.BatchNo, StockBatch.Shown(l.ExpiryDate), l.Quantity,
                    l.BonusQuantity, l.UnitPrice, l.LineTotal, l.UnitCostSdg, l.NewRetailPriceSdg, p.RetailPriceSdg, p.HasExpiry);
            })],
            attachments, settlements, invoice.Version);
    }

    public async Task<PagedResult<PurchaseInvoiceListItemDto>> SearchAsync(PurchaseInvoiceQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var invoices = db.PurchaseInvoices.AsNoTracking();
        if (query.SupplierId is { } supplierId) invoices = invoices.Where(i => i.SupplierId == supplierId);
        if (query.From is { } from) invoices = invoices.Where(i => i.InvoiceDate >= from);
        if (query.To is { } to) invoices = invoices.Where(i => i.InvoiceDate <= to);
        if (query.Status is { } status) invoices = invoices.Where(i => i.Status == (PurchaseInvoiceStatus)status);
        if (query.UnpaidOnly) invoices = invoices.Where(i => i.Status == PurchaseInvoiceStatus.Posted && i.Paid < i.Total);
        if (Text.Clean(query.Search) is { } search)
            invoices = invoices.Where(i => i.InvoiceNo.Contains(search) || i.SupplierInvoiceNo.Contains(search)
                || db.Suppliers.Any(s => s.Id == i.SupplierId && s.Name.Contains(search)));
        var total = await invoices.CountAsync(cancellationToken);
        var ordered = query.UnpaidOnly
            ? invoices.OrderBy(i => i.DueDate).ThenBy(i => i.InvoiceDate).ThenBy(i => i.Id)
            : invoices.OrderByDescending(i => i.InvoiceDate).ThenByDescending(i => i.Id);
        var today = rates.Today;
        var rows = await (from i in ordered.Skip(query.Skip).Take(query.Take)
                          join s in db.Suppliers.AsNoTracking() on i.SupplierId equals s.Id
                          select new
                          {
                              i.Id, i.InvoiceNo, i.SupplierId, SupplierName = s.Name, i.SupplierInvoiceNo, i.InvoiceDate, i.DueDate, i.Currency, i.Total, i.Paid,
                              i.Status, Attachments = db.PurchaseAttachments.Count(a => a.PurchaseInvoiceId == i.Id),
                          }).ToListAsync(cancellationToken);
        var items = rows.Select(r =>
        {
            var remaining = r.Status == PurchaseInvoiceStatus.Cancelled ? 0 : Math.Max(0, r.Total - r.Paid);
            return new PurchaseInvoiceListItemDto(r.Id, r.InvoiceNo, r.SupplierId, r.SupplierName, r.SupplierInvoiceNo, r.InvoiceDate, r.DueDate,
                (CurrencyDto)r.Currency, r.Total, r.Paid, remaining, (PurchaseInvoiceStatusDto)r.Status, remaining > 0 && r.DueDate < today, r.Attachments);
        });
        // The query keeps its order: the join can reorder rows.
        var order = query.UnpaidOnly
            ? items.OrderBy(i => i.DueDate).ThenBy(i => i.InvoiceDate).ThenBy(i => i.Id)
            : items.OrderByDescending(i => i.InvoiceDate).ThenByDescending(i => i.Id);
        return new PagedResult<PurchaseInvoiceListItemDto>([.. order], query.Page, query.Take, total);
    }

    // ------------------------------------------------------------ attachments (A15, P8)

    public async Task<PurchaseAttachmentDto> AddAttachmentAsync(long invoiceId, UploadAttachmentRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!await db.PurchaseInvoices.AnyAsync(i => i.Id == invoiceId, cancellationToken)) throw new NotFoundException("Purchase invoice", invoiceId);
        var name = Text.Clean(request.FileName) is { } n ? Path.GetFileName(n) : null;
        var type = Text.Clean(request.ContentType)?.ToLowerInvariant();
        var content = request.Content ?? [];
        if (name is null || name.Length > PurchaseAttachment.FileNameMaxLength) throw new ValidationException("FileName", "The file name is missing or too long.");
        if (type is null || !AllowedTypes.Contains(type) || !LooksLike(type, content))
            throw new ValidationException("ContentType", "Attach a PDF, JPG or PNG file.");
        if (content.Length == 0 || content.Length > PurchaseAttachment.MaxBytes)
            throw new ValidationException("Content", $"The file must be at most {PurchaseAttachment.MaxBytes / 1024 / 1024} MB.");
        var attachment = new PurchaseAttachment
        {
            PurchaseInvoiceId = invoiceId, FileName = name, ContentType = type, SizeBytes = content.Length, Content = content,
            UploadedAtUtc = rates.UtcNow, UploadedByUserId = user.UserId,
        };
        db.PurchaseAttachments.Add(attachment);
        await db.SaveChangesAsync(cancellationToken);
        var by = await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => u.Id == user.UserId).Select(u => u.FullName).FirstOrDefaultAsync(cancellationToken);
        return new PurchaseAttachmentDto(attachment.Id, attachment.FileName, attachment.ContentType, attachment.SizeBytes, attachment.UploadedAtUtc, by);
    }

    /// <summary>Checks the first bytes, so a renamed file of another kind is refused.</summary>
    private static bool LooksLike(string type, byte[] content) => type switch
    {
        "application/pdf" => content.Length > 4 && content[0] == '%' && content[1] == 'P' && content[2] == 'D' && content[3] == 'F',
        "image/png" => content.Length > 8 && content[0] == 0x89 && content[1] == 'P' && content[2] == 'N' && content[3] == 'G',
        "image/jpeg" => content.Length > 3 && content[0] == 0xFF && content[1] == 0xD8,
        _ => false,
    };

    public async Task<AttachmentContentDto> GetAttachmentAsync(long id, CancellationToken cancellationToken = default)
    {
        var a = await db.PurchaseAttachments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, cancellationToken)
            ?? throw new NotFoundException("Attachment", id);
        return new AttachmentContentDto(a.Id, a.FileName, a.ContentType, a.Content);
    }

    public async Task DeleteAttachmentAsync(long id, CancellationToken cancellationToken = default)
    {
        var a = await db.PurchaseAttachments.FirstOrDefaultAsync(x => x.Id == id, cancellationToken) ?? throw new NotFoundException("Attachment", id);
        db.PurchaseAttachments.Remove(a);
        await db.SaveChangesAsync(cancellationToken);
    }
}
