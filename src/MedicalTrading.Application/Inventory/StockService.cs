using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Application.Notifications;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Domain.Common;
using MedicalTrading.Domain.Inventory;
using MedicalTrading.Domain.Notifications;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Inventory;

public interface IStockService
{
    /// <summary>Adds stock (plan 06 §4). Repeating the same <c>RequestId</c> returns the first receipt.</summary>
    Task<StockReceiptDto> CreateReceiptAsync(CreateStockReceiptRequest request, CancellationToken cancellationToken = default);
    Task<StockReceiptDto> GetReceiptAsync(long id, CancellationToken cancellationToken = default);
    Task<PagedResult<StockReceiptDto>> GetReceiptsAsync(StockReceiptQuery query, CancellationToken cancellationToken = default);

    /// <summary>Records a request; stock changes only when it is approved.</summary>
    Task<StockAdjustmentDto> RequestAdjustmentAsync(CreateStockAdjustmentRequest request, CancellationToken cancellationToken = default);
    Task<StockAdjustmentDto> GetAdjustmentAsync(long id, CancellationToken cancellationToken = default);
    Task<PagedResult<StockAdjustmentDto>> GetAdjustmentsAsync(StockAdjustmentQuery query, CancellationToken cancellationToken = default);
    Task<StockAdjustmentDto> ApproveAdjustmentAsync(long id, DecideAdjustmentRequest request, CancellationToken cancellationToken = default);
    Task<StockAdjustmentDto> RejectAdjustmentAsync(long id, DecideAdjustmentRequest request, CancellationToken cancellationToken = default);

    /// <summary>كارت صنف: opening balance, movements and closing balance for local dates <paramref name="from"/>–<paramref name="to"/>.</summary>
    Task<ProductMovementCardDto> GetMovementCardAsync(long productId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken = default);
}

internal sealed class StockService(
    IApplicationDbContext db,
    IDbLocks locks,
    StockLedger ledger,
    NumberSequences sequences,
    IPermissionChecker permissions,
    ICurrentUser user,
    InventoryClock clock,
    INotificationSink notifications) : IStockService
{
    public const int MaxLines = 500;
    public const int MaxQuantity = 10_000_000;
    private const string ReceiptDocument = nameof(StockReceipt);
    private const string AdjustmentDocument = nameof(StockAdjustment);

    // ------------------------------------------------------------ receipts

    public async Task<StockReceiptDto> CreateReceiptAsync(CreateStockReceiptRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await FindReceiptByRequestAsync(request.RequestId, cancellationToken) is { } existing)
            return existing;

        await using var transaction = await locks.BeginAsync(cancellationToken);
        var receipt = await CreateReceiptCoreAsync(request, cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return await GetReceiptAsync(receipt.Id, cancellationToken);
    }

    /// <summary>Validates and posts a receipt inside the caller's transaction (also used by the opening-stock import).</summary>
    internal async Task<StockReceipt> CreateReceiptCoreAsync(CreateStockReceiptRequest request, CancellationToken cancellationToken)
    {
        var lines = await ValidateReceiptAsync(request, cancellationToken);
        await locks.LockProductsAsync([.. lines.Select(l => l.ProductId).Distinct()], cancellationToken);

        var number = NumberSequences.Format("SR", await sequences.NextAsync(NumberSequence.StockReceipt, cancellationToken));
        var receipt = new StockReceipt
        {
            Number = number,
            Kind = (StockReceiptKind)request.Kind,
            ReceiptDate = request.ReceiptDate,
            Notes = Text.Clean(request.Notes),
            RequestId = request.RequestId,
        };

        var movements = new List<PendingMovement>();
        var type = receipt.Kind == StockReceiptKind.Opening ? StockMovementType.Opening : StockMovementType.Receipt;
        var lineNo = 0;
        foreach (var line in lines)
        {
            var batch = await ledger.GetOrCreateBatchAsync(line.ProductId, line.BatchNo, line.ExpiryDate, cancellationToken);
            movements.Add(StockLedger.Receive(batch, line.Quantity, line.UnitCostSdg, type));
            receipt.Lines.Add(new StockReceiptLine
            {
                LineNo = ++lineNo,
                ProductId = line.ProductId,
                Batch = batch,
                BatchNo = line.BatchNo,
                ExpiryDate = line.ExpiryDate,
                Quantity = line.Quantity,
                UnitCostSdg = line.UnitCostSdg,
                RetailPriceSdg = line.RetailPriceSdg,
            });
        }
        await UpdateSellingPricesAsync(lines, number, cancellationToken);

        db.StockReceipts.Add(receipt);
        await db.SaveChangesAsync(cancellationToken); // gives the receipt and new batches their ids
        ledger.Post(movements, ReceiptDocument, receipt.Id, receipt.Number);
        await db.SaveChangesAsync(cancellationToken);
        return receipt;
    }

    private sealed record ReceiptLine(long ProductId, string BatchNo, DateOnly ExpiryDate, int Quantity, decimal UnitCostSdg, decimal RetailPriceSdg);

    /// <summary>
    /// A selling price typed on the receipt becomes the product's price, with its history (plan 12 §2, like purchase invoices).
    /// Runs after the products are locked, so it compares with the price as it is now.
    /// </summary>
    private async Task UpdateSellingPricesAsync(List<ReceiptLine> lines, string number, CancellationToken cancellationToken)
    {
        var prices = lines.GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.First().RetailPriceSdg);
        var ids = prices.Keys.ToList();
        foreach (var product in await db.Products.Where(p => ids.Contains(p.Id)).ToListAsync(cancellationToken))
        {
            var price = prices[product.Id];
            if (price == product.RetailPriceSdg) continue;
            db.ProductPriceChanges.Add(new ProductPriceChange
            {
                ProductId = product.Id, OldPriceSdg = product.RetailPriceSdg, NewPriceSdg = price, Reason = $"Stock receipt {number}",
            });
            product.RetailPriceSdg = price;
        }
    }

    private async Task<List<ReceiptLine>> ValidateReceiptAsync(CreateStockReceiptRequest request, CancellationToken cancellationToken)
    {
        var errors = new Errors();
        if (request.RequestId == Guid.Empty) errors.Add("RequestId", "A request id is required.");
        if (!Enum.IsDefined(request.Kind)) errors.Add("Kind", "Unknown receipt kind.");
        if (request.ReceiptDate > clock.Today) errors.Add("ReceiptDate", "The receipt date cannot be in the future.");
        if (Text.Clean(request.Notes)?.Length > StockReceipt.NotesMaxLength) errors.Add("Notes", $"Notes must be at most {StockReceipt.NotesMaxLength} characters.");
        var input = request.Lines ?? [];
        if (input.Count == 0) errors.Add("Lines", "Add at least one item.");
        if (input.Count > MaxLines) errors.Add("Lines", $"A receipt can have at most {MaxLines} lines.");

        var productIds = input.Select(l => l.ProductId).Distinct().ToList();
        var products = await db.Products.AsNoTracking().Where(p => productIds.Contains(p.Id))
            .Select(p => new { p.Id, p.NameAr, p.IsActive, p.HasExpiry, p.RetailPriceSdg }).ToDictionaryAsync(p => p.Id, cancellationToken);
        bool? mayChangePrice = null;

        var lines = new List<ReceiptLine>();
        for (var i = 0; i < input.Count; i++)
        {
            var l = input[i];
            var at = $"Line {i + 1}";
            if (!products.TryGetValue(l.ProductId, out var product)) { errors.Add("Lines", $"{at}: the product was not found."); continue; }
            if (!product.IsActive) errors.Add("Lines", $"{at}: {product.NameAr} is disabled.");
            var batchNo = Text.Clean(l.BatchNo) ?? "";
            if (batchNo.Length > StockBatch.BatchNoMaxLength) errors.Add("Lines", $"{at}: the batch number must be at most {StockBatch.BatchNoMaxLength} characters.");
            // Expiry is required for products that have one and refused for products that do not (client, 2026-12-15).
            if (product.HasExpiry && l.ExpiryDate is null) errors.Add("Lines", $"{at}: enter the expiry date of {product.NameAr}.");
            if (!product.HasExpiry && l.ExpiryDate is not null)
                errors.Add("Lines", $"{at}: {product.NameAr} has no expiry date (change the product if it should have one).");
            if (l.Quantity is <= 0 or > MaxQuantity) errors.Add("Lines", $"{at}: enter a quantity greater than zero.");
            if (l.UnitCostSdg < 0 || l.UnitCostSdg > Product.MaxPrice) errors.Add("Lines", $"{at}: enter a valid buying price.");
            else if (decimal.Round(l.UnitCostSdg, 4) != l.UnitCostSdg) errors.Add("Lines", $"{at}: the buying price can have at most 4 decimal places.");
            // Plan 12 §2: the selling price is required on every receipt line (the buying price may be 0, the selling price may not).
            if (l.RetailPriceSdg is not { } retail || retail <= 0 || retail > Product.MaxPrice)
                errors.Add("Lines", $"{at}: enter the selling price of {product.NameAr} (above zero).");
            else if (decimal.Round(retail, 2) != retail) errors.Add("Lines", $"{at}: the selling price can have at most 2 decimal places.");
            else if (retail != product.RetailPriceSdg && !(mayChangePrice ??= await MayChangePricesAsync(cancellationToken)))
                errors.Add("Lines", $"{at}: you may not change the selling price of {product.NameAr} (needs the products permission).");
            lines.Add(new ReceiptLine(l.ProductId, batchNo, l.ExpiryDate ?? StockBatch.NoExpiry, l.Quantity, l.UnitCostSdg, l.RetailPriceSdg ?? 0));
        }
        if (lines.GroupBy(l => l.ProductId).Any(g => g.Select(l => l.RetailPriceSdg).Distinct().Count() > 1))
            errors.Add("Lines", "A product appears with two different selling prices: a product has one selling price.");
        errors.ThrowIfAny();
        return lines;
    }

    private async Task<bool> MayChangePricesAsync(CancellationToken cancellationToken) =>
        await permissions.HasAsync(Permissions.Inventory.ProductsManage, cancellationToken) || await permissions.IsAdministratorAsync(cancellationToken);

    private async Task<StockReceiptDto?> FindReceiptByRequestAsync(Guid requestId, CancellationToken cancellationToken)
    {
        var id = await db.StockReceipts.Where(r => r.RequestId == requestId).Select(r => (long?)r.Id).FirstOrDefaultAsync(cancellationToken);
        return id is null ? null : await GetReceiptAsync(id.Value, cancellationToken);
    }

    public async Task<StockReceiptDto> GetReceiptAsync(long id, CancellationToken cancellationToken = default)
    {
        var page = await LoadReceiptsAsync(db.StockReceipts.Where(r => r.Id == id), includeLines: true, cancellationToken);
        return page.FirstOrDefault() ?? throw new NotFoundException("Stock receipt", id);
    }

    public async Task<PagedResult<StockReceiptDto>> GetReceiptsAsync(StockReceiptQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var receipts = db.StockReceipts.AsQueryable();
        if (query.From is { } from) receipts = receipts.Where(r => r.ReceiptDate >= from);
        if (query.To is { } to) receipts = receipts.Where(r => r.ReceiptDate <= to);
        if (Text.Clean(query.Search) is { } search) receipts = receipts.Where(r => r.Number.Contains(search));
        var total = await receipts.CountAsync(cancellationToken);
        var items = await LoadReceiptsAsync(
            receipts.OrderByDescending(r => r.ReceiptDate).ThenByDescending(r => r.Id).Skip(query.Skip).Take(query.Take),
            includeLines: false, cancellationToken);
        return new PagedResult<StockReceiptDto>(items, query.Page, query.Take, total);
    }

    private async Task<List<StockReceiptDto>> LoadReceiptsAsync(IQueryable<StockReceipt> receipts, bool includeLines, CancellationToken cancellationToken)
    {
        var seeCosts = await permissions.HasAsync(Permissions.Inventory.CostsView, cancellationToken);
        var headers = await (from r in receipts.AsNoTracking()
                             join u in db.Users.IgnoreQueryFilters().AsNoTracking() on r.CreatedByUserId equals u.Id into users
                             from u in users.DefaultIfEmpty()
                             select new
                             {
                                 r.Id, r.Number, r.Kind, r.ReceiptDate, r.Notes, r.CreatedAtUtc,
                                 CreatedBy = u == null ? null : u.FullName,
                                 Quantity = r.Lines.Sum(l => (int?)l.Quantity) ?? 0,
                                 Cost = r.Lines.Sum(l => (decimal?)(l.Quantity * l.UnitCostSdg)) ?? 0,
                             }).ToListAsync(cancellationToken);

        var ids = headers.Select(h => h.Id).ToList();
        var lines = !includeLines ? [] : await (
            from l in db.StockReceiptLines.AsNoTracking()
            where ids.Contains(l.StockReceiptId)
            join p in db.Products.AsNoTracking() on l.ProductId equals p.Id
            orderby l.LineNo
            select new { l.StockReceiptId, Dto = new StockReceiptLineDto(l.LineNo, l.ProductId, p.Code, p.NameAr, l.BatchNo, StockBatch.Shown(l.ExpiryDate), l.Quantity, l.UnitCostSdg, l.RetailPriceSdg) })
            .ToListAsync(cancellationToken);

        return [.. headers.Select(h => new StockReceiptDto(h.Id, h.Number, (StockReceiptKindDto)h.Kind, h.ReceiptDate, h.Notes, h.CreatedAtUtc,
            h.CreatedBy, h.Quantity, seeCosts ? h.Cost : null,
            [.. lines.Where(l => l.StockReceiptId == h.Id).Select(l => seeCosts ? l.Dto : l.Dto with { UnitCostSdg = null })]))];
    }

    // ------------------------------------------------------------ adjustments

    public async Task<StockAdjustmentDto> RequestAdjustmentAsync(CreateStockAdjustmentRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var existingId = await db.StockAdjustments.Where(a => a.RequestId == request.RequestId).Select(a => (long?)a.Id).FirstOrDefaultAsync(cancellationToken);
        if (existingId is not null)
            return await GetAdjustmentAsync(existingId.Value, cancellationToken);

        var errors = new Errors();
        if (request.RequestId == Guid.Empty) errors.Add("RequestId", "A request id is required.");
        if (!Enum.IsDefined(request.Reason)) errors.Add("Reason", "Choose a reason.");
        var notes = Text.Clean(request.Notes);
        if (request.Reason == AdjustmentReasonDto.Other && notes is null) errors.Add("Notes", "Explain the reason in the notes.");
        if (notes?.Length > StockAdjustment.NoteMaxLength) errors.Add("Notes", $"Notes must be at most {StockAdjustment.NoteMaxLength} characters.");
        var input = request.Lines ?? [];
        if (input.Count == 0) errors.Add("Lines", "Add at least one batch.");
        if (input.Count > MaxLines) errors.Add("Lines", $"An adjustment can have at most {MaxLines} lines.");
        if (input.GroupBy(l => l.BatchId).Any(g => g.Count() > 1)) errors.Add("Lines", "Each batch can appear only once.");

        var batchIds = input.Select(l => l.BatchId).ToList();
        var batches = await db.StockBatches.AsNoTracking().Include(b => b.Product).Where(b => batchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, cancellationToken);
        for (var i = 0; i < input.Count; i++)
        {
            var l = input[i];
            if (!batches.TryGetValue(l.BatchId, out var batch)) { errors.Add("Lines", $"Line {i + 1}: the batch was not found."); continue; }
            if (l.QuantityChange == 0 || Math.Abs(l.QuantityChange) > MaxQuantity) errors.Add("Lines", $"Line {i + 1}: enter a quantity to add or remove.");
            else if (batch.QuantityOnHand + l.QuantityChange < 0)
                errors.Add("Lines", $"Line {i + 1}: only {batch.QuantityOnHand} of {batch.Product!.NameAr} are in this batch.");
        }
        errors.ThrowIfAny();

        await using var transaction = await locks.BeginAsync(cancellationToken);
        var adjustment = new StockAdjustment
        {
            Number = NumberSequences.Format("ADJ", await sequences.NextAsync(NumberSequence.StockAdjustment, cancellationToken)),
            Reason = (AdjustmentReason)request.Reason,
            Notes = notes,
            RequestedByUserId = user.UserId,
            RequestedAtUtc = clock.UtcNow,
            RequestId = request.RequestId,
        };
        var lineNo = 0;
        foreach (var l in input)
            adjustment.Lines.Add(new StockAdjustmentLine
            {
                LineNo = ++lineNo, BatchId = l.BatchId, ProductId = batches[l.BatchId].ProductId, QuantityChange = l.QuantityChange,
            });
        db.StockAdjustments.Add(adjustment);
        await db.SaveChangesAsync(cancellationToken);

        // Everyone who can approve it is told (plan 07 §2), in the same transaction as the request.
        notifications.NotifyPermission(NotificationType.AdjustmentPendingApproval, NotificationSeverity.Warning,
            Permissions.Inventory.AdjustmentsApprove,
            new Dictionary<string, string>
            {
                ["number"] = adjustment.Number,
                ["reason"] = adjustment.Reason.ToString(),
                ["lines"] = adjustment.Lines.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["requestedBy"] = await UserNameAsync(user.UserId, cancellationToken),
            },
            AdjustmentDocument, adjustment.Id);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return await GetAdjustmentAsync(adjustment.Id, cancellationToken);
    }

    public async Task<StockAdjustmentDto> ApproveAdjustmentAsync(long id, DecideAdjustmentRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var transaction = await locks.BeginAsync(cancellationToken);
        var adjustment = await LoadPendingAsync(id, request, cancellationToken);

        // Plan 06 §9 I13b: the requester cannot approve their own request, except an administrator.
        if (adjustment.RequestedByUserId == user.UserId && !await permissions.IsAdministratorAsync(cancellationToken))
            throw new ForbiddenException("You cannot approve an adjustment you requested. Another manager must approve it.");

        await locks.LockProductsAsync([.. adjustment.Lines.Select(l => l.ProductId).Distinct()], cancellationToken);
        var batchIds = adjustment.Lines.Select(l => l.BatchId).ToList();
        var batches = await db.StockBatches.Include(b => b.Product).Where(b => batchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, cancellationToken);

        // Stock is re-checked now: it may have changed since the request.
        var movements = adjustment.Lines.OrderBy(l => l.BatchId).Select(l =>
        {
            var batch = batches[l.BatchId];
            return StockLedger.Change(batch, l.QuantityChange,
                l.QuantityChange > 0 ? StockMovementType.AdjustmentIn : StockMovementType.AdjustmentOut, batch.Product!.NameAr);
        }).ToList();

        await DecideAsync(adjustment, AdjustmentStatus.Approved, request.Note, cancellationToken);
        ledger.Post(movements, AdjustmentDocument, adjustment.Id, adjustment.Number);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return await GetAdjustmentAsync(id, cancellationToken);
    }

    public async Task<StockAdjustmentDto> RejectAdjustmentAsync(long id, DecideAdjustmentRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var adjustment = await LoadPendingAsync(id, request, cancellationToken);
        await DecideAsync(adjustment, AdjustmentStatus.Rejected, request.Note, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return await GetAdjustmentAsync(id, cancellationToken);
    }

    private async Task<StockAdjustment> LoadPendingAsync(long id, DecideAdjustmentRequest request, CancellationToken cancellationToken)
    {
        var adjustment = await db.StockAdjustments.Include(a => a.Lines).FirstOrDefaultAsync(a => a.Id == id, cancellationToken)
            ?? throw new NotFoundException("Stock adjustment", id);
        if (adjustment.Status != AdjustmentStatus.Pending)
            throw new BusinessRuleException($"Adjustment {adjustment.Number} was already {adjustment.Status.ToString().ToLowerInvariant()}.");
        if (adjustment.Version != request.Version)
            throw new ConflictException("This adjustment was changed by another user. Reload it and try again.");
        if (Text.Clean(request.Note)?.Length > StockAdjustment.NoteMaxLength)
            throw new ValidationException("Note", $"The note must be at most {StockAdjustment.NoteMaxLength} characters.");
        return adjustment;
    }

    private async Task DecideAsync(StockAdjustment adjustment, AdjustmentStatus status, string? note, CancellationToken cancellationToken)
    {
        // The approval request is closed for every approver; the requester is told the decision (plan 07 N4, N3).
        await notifications.CloseForEntityAsync(NotificationType.AdjustmentPendingApproval, AdjustmentDocument, adjustment.Id,
            status.ToString(), cancellationToken);
        if (adjustment.RequestedByUserId is { } requester && requester != user.UserId)
            notifications.NotifyUser(NotificationType.AdjustmentDecided, NotificationSeverity.Info, requester,
                new Dictionary<string, string>
                {
                    ["number"] = adjustment.Number,
                    ["status"] = status.ToString(),
                    ["note"] = Text.Clean(note) ?? "",
                    ["decidedBy"] = await UserNameAsync(user.UserId, cancellationToken),
                },
                AdjustmentDocument, adjustment.Id);

        adjustment.Status = status;
        adjustment.DecidedByUserId = user.UserId;
        adjustment.DecidedAtUtc = clock.UtcNow;
        adjustment.DecisionNote = Text.Clean(note);
    }

    public async Task<StockAdjustmentDto> GetAdjustmentAsync(long id, CancellationToken cancellationToken = default)
    {
        var items = await LoadAdjustmentsAsync(db.StockAdjustments.Where(a => a.Id == id), cancellationToken);
        return items.FirstOrDefault() ?? throw new NotFoundException("Stock adjustment", id);
    }

    public async Task<PagedResult<StockAdjustmentDto>> GetAdjustmentsAsync(StockAdjustmentQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var adjustments = db.StockAdjustments.AsQueryable();
        if (query.Status is { } status) adjustments = adjustments.Where(a => a.Status == (AdjustmentStatus)status);
        if (Text.Clean(query.Search) is { } search) adjustments = adjustments.Where(a => a.Number.Contains(search));
        var total = await adjustments.CountAsync(cancellationToken);
        var items = await LoadAdjustmentsAsync(
            adjustments.OrderByDescending(a => a.RequestedAtUtc).ThenByDescending(a => a.Id).Skip(query.Skip).Take(query.Take), cancellationToken);
        return new PagedResult<StockAdjustmentDto>(items, query.Page, query.Take, total);
    }

    private async Task<List<StockAdjustmentDto>> LoadAdjustmentsAsync(IQueryable<StockAdjustment> adjustments, CancellationToken cancellationToken)
    {
        var users = db.Users.IgnoreQueryFilters().AsNoTracking();
        var headers = await (from a in adjustments.AsNoTracking()
                             join r in users on a.RequestedByUserId equals r.Id into requested
                             from r in requested.DefaultIfEmpty()
                             join d in users on a.DecidedByUserId equals d.Id into decided
                             from d in decided.DefaultIfEmpty()
                             select new
                             {
                                 a.Id, a.Number, a.Reason, a.Status, a.Notes, a.RequestedAtUtc, a.RequestedByUserId,
                                 RequestedBy = r == null ? null : r.FullName,
                                 a.DecidedAtUtc, DecidedBy = d == null ? null : d.FullName, a.DecisionNote, a.Version,
                             }).ToListAsync(cancellationToken);
        var ids = headers.Select(h => h.Id).ToList();
        var lines = await (from l in db.StockAdjustmentLines.AsNoTracking()
                           where ids.Contains(l.StockAdjustmentId)
                           join b in db.StockBatches.AsNoTracking() on l.BatchId equals b.Id
                           join p in db.Products.AsNoTracking() on l.ProductId equals p.Id
                           orderby l.LineNo
                           select new
                           {
                               l.StockAdjustmentId,
                               Dto = new StockAdjustmentLineDto(l.LineNo, l.BatchId, l.ProductId, p.Code, p.NameAr, b.BatchNo, StockBatch.Shown(b.ExpiryDate),
                                   l.QuantityChange, b.QuantityOnHand),
                           }).ToListAsync(cancellationToken);
        return [.. headers.Select(h => new StockAdjustmentDto(h.Id, h.Number, (AdjustmentReasonDto)h.Reason, (AdjustmentStatusDto)h.Status,
            h.Notes, h.RequestedAtUtc, h.RequestedByUserId, h.RequestedBy, h.DecidedAtUtc, h.DecidedBy, h.DecisionNote, h.Version,
            [.. lines.Where(l => l.StockAdjustmentId == h.Id).Select(l => l.Dto)]))];
    }

    private async Task<string> UserNameAsync(long? userId, CancellationToken cancellationToken) =>
        userId is null ? "" : await db.Users.IgnoreQueryFilters().Where(u => u.Id == userId).Select(u => u.FullName).FirstOrDefaultAsync(cancellationToken) ?? "";

    // ------------------------------------------------------------ movement card

    public async Task<ProductMovementCardDto> GetMovementCardAsync(long productId, DateOnly? from, DateOnly? to, CancellationToken cancellationToken = default)
    {
        if (from is { } f && to is { } t && f > t)
            throw new ValidationException("From", "The start date must be on or before the end date.");
        var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == productId, cancellationToken)
            ?? throw new NotFoundException("Product", productId);
        var seeCosts = await permissions.HasAsync(Permissions.Inventory.CostsView, cancellationToken);

        var movements = db.StockMovements.AsNoTracking().Where(m => m.ProductId == productId);
        var opening = 0;
        if (from is { } start)
        {
            var startUtc = clock.DayStartUtc(start);
            opening = await movements.Where(m => m.OccurredAtUtc < startUtc).SumAsync(m => (int?)m.Quantity, cancellationToken) ?? 0;
            movements = movements.Where(m => m.OccurredAtUtc >= startUtc);
        }
        if (to is { } end)
        {
            var endUtc = clock.DayStartUtc(end.AddDays(1));
            movements = movements.Where(m => m.OccurredAtUtc < endUtc);
        }

        var rows = await (from m in movements
                          join b in db.StockBatches.AsNoTracking() on m.BatchId equals b.Id
                          join u in db.Users.IgnoreQueryFilters().AsNoTracking() on m.UserId equals u.Id into users
                          from u in users.DefaultIfEmpty()
                          orderby m.OccurredAtUtc, m.Id
                          select new { m.OccurredAtUtc, m.Type, b.BatchNo, b.ExpiryDate, m.Quantity, m.DocumentNumber, UserName = u == null ? null : u.FullName, m.UnitCostSdg })
            .ToListAsync(cancellationToken);

        var balance = opening;
        var result = rows.Select(r =>
        {
            balance += r.Quantity;
            return new StockMovementDto(r.OccurredAtUtc, (StockMovementTypeDto)r.Type, r.BatchNo, StockBatch.Shown(r.ExpiryDate), r.Quantity, balance,
                r.DocumentNumber, r.UserName, seeCosts ? r.UnitCostSdg : null);
        }).ToList();
        return new ProductMovementCardDto(product.Id, product.Code, product.NameAr, from, to, opening, balance, result);
    }
}
