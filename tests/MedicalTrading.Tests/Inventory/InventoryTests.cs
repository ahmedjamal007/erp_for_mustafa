using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Domain.Inventory;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Tests.Inventory;

public sealed class CatalogTests : IDisposable
{
    private readonly InventoryTestContext _t = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _t.Dispose();

    [Fact]
    public async Task Product_codes_are_numbered_automatically()
    {
        var first = await _t.ProductAsync("Gloves");
        var second = await _t.ProductAsync("Masks");

        Assert.Equal("P000001", first.Code);
        Assert.Equal("P000002", second.Code);
        Assert.Equal(0, first.QuantityOnHand);
    }

    [Fact]
    public async Task A_barcode_belongs_to_one_product_only()
    {
        await _t.ProductAsync("Gloves", barcode: "6281000000017");
        await Assert.ThrowsAsync<ConflictException>(() => _t.ProductAsync("Masks", barcode: "6281000000017"));
    }

    [Theory]
    [InlineData("", 10, "NameAr")]
    [InlineData("Gloves", -1, "RetailPriceSdg")]
    [InlineData("Gloves", 10.123, "RetailPriceSdg")]
    public async Task Product_validation(string name, double price, string field)
    {
        var ex = await Assert.ThrowsAsync<ValidationException>(() => _t.ProductAsync(name, (decimal)price));
        Assert.Contains(field, ex.Errors.Keys);
    }

    [Fact]
    public async Task Changing_the_retail_price_keeps_its_history()
    {
        var p = await _t.ProductAsync("Gloves", 100m);

        var updated = await _t.Catalog.UpdateProductAsync(p.Id,
            new SaveProductRequest(null, "Gloves", null, null, null, 120m, 0, null, true, p.Version, "supplier increase"), Ct);

        var history = Assert.Single(await _t.Catalog.GetPriceHistoryAsync(p.Id, Ct));
        Assert.Equal(100m, history.OldPriceSdg);
        Assert.Equal(120m, history.NewPriceSdg);
        Assert.Equal("supplier increase", history.Reason);
        Assert.Equal(120m, updated.RetailPriceSdg);
    }

    [Fact]
    public async Task Editing_an_old_version_is_a_conflict()
    {
        var p = await _t.ProductAsync("Gloves");
        await _t.Catalog.UpdateProductAsync(p.Id, new SaveProductRequest(null, "Gloves L", null, null, null, 100m, 0, null, true, p.Version), Ct);

        await Assert.ThrowsAsync<ConflictException>(() => _t.Catalog.UpdateProductAsync(p.Id,
            new SaveProductRequest(null, "Gloves M", null, null, null, 100m, 0, null, true, p.Version), Ct));
    }

    [Fact]
    public async Task Search_puts_an_exact_barcode_first_and_hides_disabled_products()
    {
        var byName = await _t.ProductAsync("Syringe 6281 pack");
        var byBarcode = await _t.ProductAsync("Gauze", barcode: "6281");
        var disabled = await _t.ProductAsync("Syringe old");
        await _t.Catalog.UpdateProductAsync(disabled.Id, new SaveProductRequest(null, "Syringe old", null, null, null, 100m, 0, null, false, disabled.Version), Ct);

        var found = await _t.Catalog.SearchProductsAsync(new ProductQuery { Search = "6281" }, Ct);
        Assert.Equal([byBarcode.Id, byName.Id], found.Items.Select(p => p.Id));

        var syringes = await _t.Catalog.SearchProductsAsync(new ProductQuery { Search = "Syringe" }, Ct);
        Assert.DoesNotContain(syringes.Items, p => p.Id == disabled.Id);
        var all = await _t.Catalog.SearchProductsAsync(new ProductQuery { Search = "Syringe", IncludeInactive = true }, Ct);
        Assert.Contains(all.Items, p => p.Id == disabled.Id);
    }

    [Fact]
    public async Task A_disabled_category_cannot_be_chosen_for_a_new_product()
    {
        var category = await _t.Catalog.CreateCategoryAsync(new SaveCategoryRequest("Old", null, false, 0), Ct);
        await Assert.ThrowsAsync<ValidationException>(() => _t.Catalog.CreateProductAsync(
            new SaveProductRequest(null, "Gloves", null, category.Id, null, 10m, 0, null, true, 0), Ct));
    }

    [Fact]
    public async Task Buying_prices_are_hidden_without_the_costs_permission()
    {
        var p = await _t.ProductAsync();
        await _t.ReceiveAsync(p.Id, 10, 40m, _t.Today.AddYears(1));
        _t.Permissions.Granted.Remove(Permissions.Inventory.CostsView);

        Assert.Null(Assert.Single(await _t.Catalog.GetBatchesAsync(p.Id, false, Ct)).UnitCostSdg);
        Assert.Null(Assert.Single(await _t.Reports.GetStockListAsync(false, Ct)).CostValueSdg);
    }
}

public sealed class StockTests : IDisposable
{
    private readonly InventoryTestContext _t = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _t.Dispose();

    private async Task<StockBatch> BatchAsync(long productId) =>
        await _t.Db.StockBatches.AsNoTracking().SingleAsync(b => b.ProductId == productId, Ct);

    [Fact]
    public async Task A_receipt_adds_stock_to_a_batch_and_writes_a_movement()
    {
        var p = await _t.ProductAsync();
        var expiry = _t.Today.AddMonths(18);

        var receipt = await _t.ReceiveAsync(p.Id, 100, 50m, expiry, "LOT-1");

        Assert.Equal("SR-000001", receipt.Number);
        Assert.Equal(100, receipt.TotalQuantity);
        Assert.Equal(5000m, receipt.TotalCostSdg);
        var batch = await BatchAsync(p.Id);
        Assert.Equal((100, 50m, "LOT-1", expiry), (batch.QuantityOnHand, batch.UnitCostSdg, batch.BatchNo, batch.ExpiryDate));
        var movement = await _t.Db.StockMovements.SingleAsync(Ct);
        Assert.Equal((StockMovementType.Receipt, 100, 100, "SR-000001"), (movement.Type, movement.Quantity, movement.BatchBalanceAfter, movement.DocumentNumber));
    }

    [Fact]
    public async Task Same_batch_and_expiry_merge_with_a_weighted_average_cost()
    {
        var p = await _t.ProductAsync();
        var expiry = _t.Today.AddYears(1);

        await _t.ReceiveAsync(p.Id, 100, 50m, expiry, "A");
        await _t.ReceiveAsync(p.Id, 300, 70m, expiry, "A");

        var batch = await BatchAsync(p.Id);
        Assert.Equal(400, batch.QuantityOnHand);
        Assert.Equal(65m, batch.UnitCostSdg); // (100×50 + 300×70) / 400
    }

    [Fact]
    public async Task A_different_expiry_or_batch_number_is_a_different_batch()
    {
        var p = await _t.ProductAsync();
        await _t.ReceiveAsync(p.Id, 10, 50m, _t.Today.AddYears(1));
        await _t.ReceiveAsync(p.Id, 10, 50m, _t.Today.AddYears(2));
        await _t.ReceiveAsync(p.Id, 10, 50m, _t.Today.AddYears(1), "B7");

        Assert.Equal(3, await _t.Db.StockBatches.CountAsync(Ct));
        Assert.Equal(30, (await _t.Catalog.GetProductAsync(p.Id, Ct)).QuantityOnHand);
    }

    [Fact]
    public async Task Two_lines_for_the_same_batch_in_one_receipt_go_into_one_batch()
    {
        var p = await _t.ProductAsync();
        var expiry = _t.Today.AddYears(1);
        await _t.Stock.CreateReceiptAsync(new CreateStockReceiptRequest(_t.Today, null,
            [new(p.Id, "X", expiry, 10, 10m, 100m), new(p.Id, "X", expiry, 30, 30m, 100m)], Guid.NewGuid()), Ct);

        var batch = await BatchAsync(p.Id);
        Assert.Equal((40, 25m), (batch.QuantityOnHand, batch.UnitCostSdg));
    }

    [Fact]
    public async Task Repeating_a_request_returns_the_first_receipt()
    {
        var p = await _t.ProductAsync();
        var request = new CreateStockReceiptRequest(_t.Today, null, [new(p.Id, null, _t.Today.AddYears(1), 10, 10m, 100m)], Guid.NewGuid());

        var first = await _t.Stock.CreateReceiptAsync(request, Ct);
        var again = await _t.Stock.CreateReceiptAsync(request, Ct);

        Assert.Equal(first.Id, again.Id);
        Assert.Equal(10, (await BatchAsync(p.Id)).QuantityOnHand);
    }

    [Fact]
    public async Task Receipt_validation_reports_every_line()
    {
        var p = await _t.ProductAsync();
        var ex = await Assert.ThrowsAsync<ValidationException>(() => _t.Stock.CreateReceiptAsync(new CreateStockReceiptRequest(
            _t.Today.AddDays(1), null,
            [new(p.Id, null, default, 0, -1m, null), new(999, null, _t.Today, 1, 1m, 100m)], Guid.NewGuid()), Ct));

        Assert.Contains("ReceiptDate", ex.Errors.Keys);
        Assert.Equal(5, ex.Errors["Lines"].Length); // expiry, quantity, buying price, selling price, unknown product
        Assert.Empty(await _t.Db.StockBatches.ToListAsync(Ct));
    }

    [Fact]
    public async Task A_receipt_needs_a_selling_price_and_a_new_one_becomes_the_products_price()
    {
        // Plan 12 §2: buying price 0 is fine (a gift), the selling price is required and above zero.
        var p = await _t.ProductAsync(price: 100m);
        var expiry = _t.Today.AddYears(1);
        StockReceiptLineInput L(decimal cost, decimal? retail) => new(p.Id, null, expiry, 5, cost, retail);
        foreach (var retail in new decimal?[] { null, 0m, -5m, 10.555m })
            await Assert.ThrowsAsync<ValidationException>(() =>
                _t.Stock.CreateReceiptAsync(new CreateStockReceiptRequest(_t.Today, null, [L(10m, retail)], Guid.NewGuid()), Ct));
        var twoPrices = await Assert.ThrowsAsync<ValidationException>(() =>
            _t.Stock.CreateReceiptAsync(new CreateStockReceiptRequest(_t.Today, null, [L(10m, 120m), L(10m, 130m)], Guid.NewGuid()), Ct));
        Assert.Contains(twoPrices.Errors["Lines"], e => e.Contains("two different selling prices", StringComparison.Ordinal));
        Assert.Empty(await _t.Db.StockReceipts.ToListAsync(Ct));

        var gift = await _t.Stock.CreateReceiptAsync(new CreateStockReceiptRequest(_t.Today, null, [L(0m, 100m)], Guid.NewGuid()), Ct);
        Assert.Equal((0m, 100m), (Assert.Single(gift.Lines).UnitCostSdg, gift.Lines[0].RetailPriceSdg));
        Assert.Empty(await _t.Db.ProductPriceChanges.ToListAsync(Ct)); // same price: no history

        var dearer = await _t.Stock.CreateReceiptAsync(new CreateStockReceiptRequest(_t.Today, null, [L(80m, 125m)], Guid.NewGuid()), Ct);
        Assert.Equal(125m, await _t.PriceAsync(p.Id));
        Assert.Equal(125m, (await _t.Stock.GetReceiptAsync(dearer.Id, Ct)).Lines[0].RetailPriceSdg);
        var change = Assert.Single(await _t.Catalog.GetPriceHistoryAsync(p.Id, Ct));
        Assert.Equal((100m, 125m, $"Stock receipt {dearer.Number}"), (change.OldPriceSdg, change.NewPriceSdg, change.Reason));
    }

    [Fact]
    public async Task Only_users_who_manage_products_may_change_the_selling_price_on_a_receipt()
    {
        var p = await _t.ProductAsync(price: 100m);
        _t.Permissions.Granted.Remove(Permissions.Inventory.ProductsManage);

        var ex = await Assert.ThrowsAsync<ValidationException>(() => _t.ReceiveAsync(p.Id, 5, 50m, _t.Today.AddYears(1), retail: 150m));
        Assert.Contains(ex.Errors["Lines"], e => e.Contains("may not change the selling price", StringComparison.Ordinal));

        await _t.ReceiveAsync(p.Id, 5, 50m, _t.Today.AddYears(1), retail: 100m); // the current price is always accepted
        Assert.Equal(100m, await _t.PriceAsync(p.Id));
    }

    // ------------------------------------------------------------ adjustments

    private async Task<(ProductDto Product, long BatchId)> StockedAsync(int quantity = 50)
    {
        var p = await _t.ProductAsync();
        await _t.ReceiveAsync(p.Id, quantity, 20m, _t.Today.AddYears(1));
        return (p, (await BatchAsync(p.Id)).Id);
    }

    private Task<StockAdjustmentDto> RequestAsync(long batchId, int change, AdjustmentReasonDto reason = AdjustmentReasonDto.Damaged) =>
        _t.Stock.RequestAdjustmentAsync(new CreateStockAdjustmentRequest(reason, null, [new(batchId, change)], Guid.NewGuid()), Ct);

    [Fact]
    public async Task An_adjustment_request_changes_nothing_until_another_manager_approves_it()
    {
        var (p, batchId) = await StockedAsync();

        var request = await RequestAsync(batchId, -5);
        Assert.Equal(AdjustmentStatusDto.Pending, request.Status);
        Assert.Equal(50, (await BatchAsync(p.Id)).QuantityOnHand);

        _t.Use(2); // the manager
        var approved = await _t.Stock.ApproveAdjustmentAsync(request.Id, new DecideAdjustmentRequest("checked", request.Version), Ct);

        Assert.Equal(AdjustmentStatusDto.Approved, approved.Status);
        Assert.Equal(45, (await BatchAsync(p.Id)).QuantityOnHand);
        var movement = await _t.Db.StockMovements.OrderBy(m => m.Id).LastAsync(Ct);
        Assert.Equal((StockMovementType.AdjustmentOut, -5, request.Number), (movement.Type, movement.Quantity, movement.DocumentNumber));
    }

    [Fact]
    public async Task The_requester_cannot_approve_their_own_adjustment_unless_administrator()
    {
        var (_, batchId) = await StockedAsync();
        var request = await RequestAsync(batchId, -5);

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            _t.Stock.ApproveAdjustmentAsync(request.Id, new DecideAdjustmentRequest(null, request.Version), Ct));

        _t.Permissions.IsAdministrator = true;
        var approved = await _t.Stock.ApproveAdjustmentAsync(request.Id, new DecideAdjustmentRequest(null, request.Version), Ct);
        Assert.Equal(AdjustmentStatusDto.Approved, approved.Status);
    }

    [Fact]
    public async Task Stock_is_checked_again_at_approval_and_never_goes_below_zero()
    {
        var (p, batchId) = await StockedAsync(10);
        var first = await RequestAsync(batchId, -8);
        var second = await RequestAsync(batchId, -8);

        _t.Use(2);
        await _t.Stock.ApproveAdjustmentAsync(first.Id, new DecideAdjustmentRequest(null, first.Version), Ct);
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            _t.Stock.ApproveAdjustmentAsync(second.Id, new DecideAdjustmentRequest(null, second.Version), Ct));

        _t.Use(2);
        Assert.Equal(2, (await BatchAsync(p.Id)).QuantityOnHand);
        Assert.Equal(AdjustmentStatusDto.Pending, (await _t.Stock.GetAdjustmentAsync(second.Id, Ct)).Status);
    }

    [Fact]
    public async Task A_decided_adjustment_cannot_be_decided_again()
    {
        var (_, batchId) = await StockedAsync();
        var request = await RequestAsync(batchId, 3, AdjustmentReasonDto.CountDifference);

        _t.Use(2);
        var rejected = await _t.Stock.RejectAdjustmentAsync(request.Id, new DecideAdjustmentRequest("wrong count", request.Version), Ct);
        Assert.Equal(AdjustmentStatusDto.Rejected, rejected.Status);

        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            _t.Stock.ApproveAdjustmentAsync(request.Id, new DecideAdjustmentRequest(null, rejected.Version), Ct));
    }

    [Fact]
    public async Task Adjustment_request_validation()
    {
        var (_, batchId) = await StockedAsync(10);

        await Assert.ThrowsAsync<ValidationException>(() => RequestAsync(batchId, -11)); // more than in the batch
        await Assert.ThrowsAsync<ValidationException>(() => RequestAsync(batchId, 0));
        await Assert.ThrowsAsync<ValidationException>(() => RequestAsync(batchId, -1, AdjustmentReasonDto.Other)); // "other" needs a note
    }

    // ------------------------------------------------------------ movement card and reports

    [Fact]
    public async Task Movement_card_shows_opening_running_and_closing_balances()
    {
        var p = await _t.ProductAsync();
        await _t.ReceiveAsync(p.Id, 100, 10m, _t.Today.AddYears(1));          // 15 Dec
        _t.Clock.UtcNow = _t.Clock.UtcNow.AddDays(1);
        await _t.ReceiveAsync(p.Id, 20, 10m, _t.Today.AddYears(2));           // 16 Dec
        var batchId = (await _t.Db.StockBatches.FirstAsync(b => b.ProductId == p.Id, Ct)).Id;
        var adj = await RequestAsync(batchId, -30);
        _t.Use(2);
        await _t.Stock.ApproveAdjustmentAsync(adj.Id, new DecideAdjustmentRequest(null, adj.Version), Ct);

        var card = await _t.Stock.GetMovementCardAsync(p.Id, _t.Today, _t.Today, Ct);

        Assert.Equal(100, card.OpeningBalance);
        Assert.Equal([120, 90], card.Movements.Select(m => m.ProductBalanceAfter));
        Assert.Equal(90, card.ClosingBalance);
    }

    [Fact]
    public async Task Expiry_report_uses_the_warning_setting()
    {
        var p = await _t.ProductAsync();
        await _t.ReceiveAsync(p.Id, 5, 1m, _t.Today.AddDays(-1));  // expired (received earlier)
        await _t.ReceiveAsync(p.Id, 5, 1m, _t.Today.AddDays(30));  // soon
        await _t.ReceiveAsync(p.Id, 5, 1m, _t.Today.AddDays(200)); // fine

        var settings = await _t.Reports.GetSettingsAsync(Ct);
        Assert.Equal(90, settings.ExpiryWarningDays);
        var report = await _t.Reports.GetExpiringAsync(null, Ct);
        Assert.Equal([ExpiryStateDto.Expired, ExpiryStateDto.ExpiringSoon], report.Select(r => r.State));
        Assert.Equal([-1, 30], report.Select(r => r.DaysLeft));

        await _t.Reports.UpdateSettingsAsync(new InventorySettingsDto(10, settings.Version), Ct);
        Assert.Single(await _t.Reports.GetExpiringAsync(null, Ct));
    }

    [Fact]
    public async Task Low_stock_lists_products_at_or_below_their_minimum()
    {
        var low = await _t.ProductAsync("Low", minStock: 10);
        var ok = await _t.ProductAsync("Ok", minStock: 10);
        await _t.ProductAsync("No minimum");
        await _t.ReceiveAsync(low.Id, 10, 1m, _t.Today.AddYears(1));
        await _t.ReceiveAsync(ok.Id, 11, 1m, _t.Today.AddYears(1));

        var report = await _t.Reports.GetLowStockAsync(Ct);

        Assert.Equal([low.Id], report.Select(r => r.ProductId));
    }
}

public sealed class OpeningStockImportTests : IDisposable
{
    private readonly InventoryTestContext _t = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _t.Dispose();

    private static OpeningStockRow Row(int n, string? code = null, string? barcode = null, string? name = null, string? category = null,
        string? retail = null, string? batch = null, string? expiry = "2027-06-30", string? qty = "10", string? cost = "5") =>
        new(n, code, barcode, name, null, category, retail, batch, expiry, qty, cost);

    [Fact]
    public async Task A_valid_file_creates_new_products_and_one_opening_receipt()
    {
        var existing = await _t.ProductAsync("Gauze");
        OpeningStockRow[] rows =
        [
            Row(2, code: existing.Code, batch: "G1"),
            Row(3, barcode: "111", name: "قفازات", category: "Gloves", retail: "150", qty: "1,000", cost: "100.5"),
            Row(4, barcode: "111", name: "قفازات", category: "Gloves", retail: "150", batch: "L2", expiry: "31/12/2027"),
        ];

        var check = await _t.Import.ValidateAsync(rows, Ct);
        Assert.True(check.IsValid);
        Assert.Equal(1, check.NewProducts);
        Assert.Empty(await _t.Db.StockReceipts.ToListAsync(Ct)); // validation saves nothing

        var result = await _t.Import.ImportAsync(new OpeningStockImportRequest(rows, Guid.NewGuid()), Ct);

        Assert.True(result.IsValid);
        Assert.Equal("SR-000001", result.ReceiptNumber);
        var gloves = await _t.Db.Products.Include(p => p.Category).SingleAsync(p => p.Barcode == "111", Ct);
        Assert.Equal(("قفازات", "Gloves", 150m), (gloves.NameAr, gloves.Category!.NameAr, gloves.RetailPriceSdg));
        Assert.Equal(1010, await _t.Db.StockBatches.Where(b => b.ProductId == gloves.Id).SumAsync(b => b.QuantityOnHand, Ct));
        Assert.Equal(StockReceiptKind.Opening, (await _t.Db.StockReceipts.SingleAsync(Ct)).Kind);
        Assert.All(await _t.Db.StockMovements.ToListAsync(Ct), m => Assert.Equal(StockMovementType.Opening, m.Type));
    }

    [Fact]
    public async Task Any_error_reports_all_rows_and_saves_nothing()
    {
        OpeningStockRow[] rows =
        [
            Row(2, code: "P999999"),
            Row(3, name: null, barcode: null),
            Row(4, name: "Masks", retail: "10", expiry: "soon", qty: "-3", cost: "x"),
            Row(5, name: "Masks", retail: "10"),
            Row(6, name: "Masks", retail: "10"),
        ];

        var result = await _t.Import.ImportAsync(new OpeningStockImportRequest(rows, Guid.NewGuid()), Ct);

        Assert.False(result.IsValid);
        Assert.Equal([2, 3, 4, 6], result.Errors.Select(e => e.RowNumber));
        Assert.Contains("expiry", result.Errors.Single(e => e.RowNumber == 4).Message, StringComparison.Ordinal);
        Assert.Contains("earlier row", result.Errors.Single(e => e.RowNumber == 6).Message, StringComparison.Ordinal);
        Assert.Empty(await _t.Db.Products.ToListAsync(Ct));
        Assert.Empty(await _t.Db.StockBatches.ToListAsync(Ct));
    }

    [Fact]
    public async Task Imported_rows_carry_a_selling_price_and_may_replace_an_existing_products_price()
    {
        // Plan 12 §2: a new product needs a price above zero; for an existing product a price replaces it, an empty cell keeps it.
        var kept = await _t.ProductAsync("Gauze", price: 40m);
        var changed = await _t.ProductAsync("Cotton", price: 30m);
        var free = await _t.ProductAsync("Sample", price: 0m);

        var bad = await _t.Import.ValidateAsync([Row(2, name: "Masks", retail: "0"), Row(3, code: free.Code), Row(4, code: kept.Code, retail: "-1")], Ct);
        Assert.Equal([2, 3, 4], bad.Errors.Select(e => e.RowNumber));

        var result = await _t.Import.ImportAsync(new OpeningStockImportRequest(
            [Row(2, code: kept.Code), Row(3, code: changed.Code, retail: "35", cost: "0")], Guid.NewGuid()), Ct);

        Assert.True(result.IsValid);
        Assert.Equal((40m, 35m), (await _t.PriceAsync(kept.Id), await _t.PriceAsync(changed.Id)));
        var lines = await _t.Db.StockReceiptLines.OrderBy(l => l.LineNo).ToListAsync(Ct);
        Assert.Equal([40m, 35m], lines.Select(l => l.RetailPriceSdg));
        Assert.Equal(0m, lines[1].UnitCostSdg);
    }

    [Fact]
    public async Task New_products_need_the_products_permission()
    {
        _t.Permissions.Granted.Remove(Permissions.Inventory.ProductsManage);
        await Assert.ThrowsAsync<ForbiddenException>(() => _t.Import.ImportAsync(
            new OpeningStockImportRequest([Row(2, name: "Masks", retail: "10")], Guid.NewGuid()), Ct));
    }

    [Fact]
    public async Task Importing_the_same_request_twice_saves_once()
    {
        var request = new OpeningStockImportRequest([Row(2, name: "Masks", retail: "10")], Guid.NewGuid());
        await _t.Import.ImportAsync(request, Ct);
        var again = await _t.Import.ImportAsync(request, Ct);

        Assert.Equal("SR-000001", again.ReceiptNumber);
        Assert.Equal(1, await _t.Db.StockReceipts.CountAsync(Ct));
        Assert.Equal(1, await _t.Db.Products.CountAsync(Ct));
    }
}

public sealed class OptionalExpiryTests : IDisposable
{
    private readonly InventoryTestContext _t = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _t.Dispose();

    private Task<ProductDto> NoExpiryProductAsync(string name = "Digital thermometer") =>
        _t.Catalog.CreateProductAsync(new SaveProductRequest(null, name, null, null, null, 3500m, 0, null, true, 0, HasExpiry: false), Ct);

    private async Task<StockReceiptDto> ReceiveAsync(long productId, DateOnly? expiry, int qty = 5, string? batch = null) =>
        await _t.Stock.CreateReceiptAsync(new CreateStockReceiptRequest(_t.Today, null, [new(productId, batch, expiry, qty, 100m, await _t.PriceAsync(productId))], Guid.NewGuid()), Ct);

    [Fact]
    public async Task A_product_without_expiry_is_received_without_a_date_and_never_expires()
    {
        var p = await NoExpiryProductAsync();
        await ReceiveAsync(p.Id, null);
        await ReceiveAsync(p.Id, null); // same (empty) batch: merged

        var batch = Assert.Single(await _t.Catalog.GetBatchesAsync(p.Id, false, Ct));
        Assert.Null(batch.ExpiryDate);
        Assert.Equal(10, batch.QuantityOnHand);
        Assert.Equal(ExpiryStateDto.Ok, batch.ExpiryState);
        var listed = Assert.Single((await _t.Catalog.SearchProductsAsync(new ProductQuery(), Ct)).Items);
        Assert.False(listed.HasExpiry);
        Assert.Null(listed.NearestExpiry);
        Assert.Empty(await _t.Reports.GetExpiringAsync(730, Ct));
    }

    [Fact]
    public async Task The_product_setting_decides_whether_an_expiry_date_is_required()
    {
        var withExpiry = await _t.ProductAsync("Insulin syringe");
        var without = await NoExpiryProductAsync();

        var missing = await Assert.ThrowsAsync<ValidationException>(() => ReceiveAsync(withExpiry.Id, null));
        Assert.Contains("enter the expiry date", missing.Errors["Lines"][0], StringComparison.Ordinal);
        var extra = await Assert.ThrowsAsync<ValidationException>(() => ReceiveAsync(without.Id, _t.Today.AddYears(1)));
        Assert.Contains("has no expiry date", extra.Errors["Lines"][0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Import_creates_new_products_without_expiry_from_rows_without_a_date()
    {
        static OpeningStockRow Row(int n, string name, string? expiry) => new(n, null, null, name, null, null, "100", null, expiry, "5", "50");

        var mixed = await _t.Import.ValidateAsync([Row(2, "Thermometer", null), Row(3, "Thermometer", "2028-01-31")], Ct);
        Assert.Contains(mixed.Errors, e => e.RowNumber == 3 && e.Message.Contains("must all have", StringComparison.Ordinal));

        var result = await _t.Import.ImportAsync(new OpeningStockImportRequest(
            [Row(2, "Thermometer", null), Row(3, "Gauze", "2028-01-31")], Guid.NewGuid()), Ct);
        Assert.True(result.IsValid);
        Assert.False((await _t.Db.Products.SingleAsync(p => p.NameAr == "Thermometer", Ct)).HasExpiry);
        Assert.True((await _t.Db.Products.SingleAsync(p => p.NameAr == "Gauze", Ct)).HasExpiry);

        // An existing product with an expiry date still needs one.
        var gauze = await _t.Db.Products.SingleAsync(p => p.NameAr == "Gauze", Ct);
        var check = await _t.Import.ValidateAsync([new OpeningStockRow(2, gauze.Code, null, null, null, null, null, null, null, "5", "50")], Ct);
        Assert.Contains("enter the expiry date", Assert.Single(check.Errors).Message, StringComparison.Ordinal);
    }
}

public sealed class PurgeTests : IDisposable
{
    private readonly InventoryTestContext _t = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public PurgeTests() => _t.Permissions.IsAdministrator = true;

    public void Dispose() => _t.Dispose();

    [Fact]
    public async Task Deleting_selected_products_removes_their_stock_and_history_only()
    {
        var gone = await _t.ProductAsync("Gloves");
        var kept = await _t.ProductAsync("Masks");
        await _t.Stock.CreateReceiptAsync(new CreateStockReceiptRequest(_t.Today, null,
            [new(gone.Id, null, _t.Today.AddYears(1), 10, 1m, 100m), new(kept.Id, null, _t.Today.AddYears(1), 10, 1m, 100m)], Guid.NewGuid()), Ct); // shared receipt
        await _t.ReceiveAsync(gone.Id, 5, 1m, _t.Today.AddYears(2)); // receipt with only the deleted product
        await _t.Catalog.UpdateProductAsync(gone.Id, new SaveProductRequest(null, "Gloves", null, null, null, 120m, 0, null, true, 1), Ct);

        var result = await _t.Purge.DeleteProductsAsync(new DeleteProductsRequest([gone.Id], "DELETE"), Ct);

        Assert.Equal((1, 2, 1, 2), (result.Products, result.Batches, result.Receipts, result.Movements));
        Assert.Equal([kept.Id], await _t.Db.Products.Select(p => p.Id).ToListAsync(Ct));
        Assert.Equal(1, await _t.Db.StockReceipts.CountAsync(Ct)); // the shared receipt stays with its other line
        Assert.All(await _t.Db.StockReceiptLines.ToListAsync(Ct), l => Assert.Equal(kept.Id, l.ProductId));
        Assert.Empty(await _t.Db.ProductPriceChanges.ToListAsync(Ct));
        Assert.Contains(await _t.Db.AuditLogs.ToListAsync(Ct), a => a.EntityType == "Inventory.DeleteProducts");
    }

    [Fact]
    public async Task Reset_clears_everything_and_numbering_restarts()
    {
        var p = await _t.ProductAsync("Gloves");
        await _t.Catalog.CreateCategoryAsync(new SaveCategoryRequest("Old", null, true, 0), Ct);
        await _t.ReceiveAsync(p.Id, 10, 1m, _t.Today.AddYears(1));

        var result = await _t.Purge.ResetAsync(new ResetInventoryRequest("حذف"), Ct);

        Assert.Equal((1, 1), (result.Products, result.Categories));
        Assert.Empty(await _t.Db.Products.ToListAsync(Ct));
        Assert.Empty(await _t.Db.StockMovements.ToListAsync(Ct));
        Assert.Equal("P000001", (await _t.ProductAsync("Fresh start")).Code);
        Assert.Equal("SR-000001", (await _t.ReceiveAsync((await _t.Db.Products.SingleAsync(Ct)).Id, 1, 1m, _t.Today.AddYears(1))).Number);
    }

    [Fact]
    public async Task Deleting_needs_an_administrator_the_word_and_a_recent_backup()
    {
        var p = await _t.ProductAsync();

        await Assert.ThrowsAsync<ValidationException>(() => _t.Purge.DeleteProductsAsync(new DeleteProductsRequest([p.Id], "yes"), Ct));
        _t.Backup.HasRecent = false;
        var noBackup = await Assert.ThrowsAsync<BusinessRuleException>(() => _t.Purge.ResetAsync(new ResetInventoryRequest("DELETE"), Ct));
        Assert.Contains("Backup Now", noBackup.Message, StringComparison.Ordinal);
        _t.Backup.HasRecent = true;
        _t.Permissions.IsAdministrator = false;
        await Assert.ThrowsAsync<ForbiddenException>(() => _t.Purge.ResetAsync(new ResetInventoryRequest("DELETE"), Ct));

        Assert.Single(await _t.Db.Products.ToListAsync(Ct));
    }
}
