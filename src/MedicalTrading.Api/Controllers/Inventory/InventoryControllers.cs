using MedicalTrading.Api.Security;
using MedicalTrading.Application.Inventory;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Contracts.Security;
using Microsoft.AspNetCore.Mvc;

namespace MedicalTrading.Api.Controllers.Inventory;

/// <summary>Categories and products (plan 06). Reading needs inventory.view; changes need inventory.products.manage.</summary>
[HasPermission(Permissions.Inventory.View)]
public sealed class CatalogController(ICatalogService catalog) : ApiControllerBase
{
    [HttpGet(ApiRoutes.Inventory.Categories)]
    public Task<IReadOnlyList<CategoryDto>> Categories([FromQuery] bool includeInactive, CancellationToken ct) =>
        catalog.GetCategoriesAsync(includeInactive, ct);

    [HasPermission(Permissions.Inventory.ProductsManage)]
    [HttpPost(ApiRoutes.Inventory.Categories)]
    public Task<CategoryDto> CreateCategory(SaveCategoryRequest request, CancellationToken ct) => catalog.CreateCategoryAsync(request, ct);

    [HasPermission(Permissions.Inventory.ProductsManage)]
    [HttpPut(ApiRoutes.Inventory.Category)]
    public Task<CategoryDto> UpdateCategory(long id, SaveCategoryRequest request, CancellationToken ct) => catalog.UpdateCategoryAsync(id, request, ct);

    [HttpGet(ApiRoutes.Inventory.Products)]
    public Task<PagedResult<ProductListItemDto>> Products([FromQuery] ProductQuery query, CancellationToken ct) =>
        catalog.SearchProductsAsync(query, ct);

    [HttpGet(ApiRoutes.Inventory.Product)]
    public Task<ProductDto> Product(long id, CancellationToken ct) => catalog.GetProductAsync(id, ct);

    [HasPermission(Permissions.Inventory.ProductsManage)]
    [HttpPost(ApiRoutes.Inventory.Products)]
    public Task<ProductDto> CreateProduct(SaveProductRequest request, CancellationToken ct) => catalog.CreateProductAsync(request, ct);

    [HasPermission(Permissions.Inventory.ProductsManage)]
    [HttpPut(ApiRoutes.Inventory.Product)]
    public Task<ProductDto> UpdateProduct(long id, SaveProductRequest request, CancellationToken ct) => catalog.UpdateProductAsync(id, request, ct);

    [HttpGet(ApiRoutes.Inventory.ProductPriceHistory)]
    public Task<IReadOnlyList<PriceChangeDto>> PriceHistory(long id, CancellationToken ct) => catalog.GetPriceHistoryAsync(id, ct);

    /// <summary>Deletes the selected products with all their stock and history (administrators; needs a recent backup).</summary>
    [HasPermission(Permissions.Administration.Settings)]
    [HttpPost(ApiRoutes.Inventory.ProductsDelete)]
    public Task<PurgeResultDto> DeleteProducts(DeleteProductsRequest request, [FromServices] IInventoryPurgeService purge, CancellationToken ct) =>
        purge.DeleteProductsAsync(request, ct);

    /// <summary>Deletes all inventory data; numbering restarts (administrators; needs a recent backup).</summary>
    [HasPermission(Permissions.Administration.Settings)]
    [HttpPost(ApiRoutes.Inventory.Reset)]
    public Task<PurgeResultDto> Reset(ResetInventoryRequest request, [FromServices] IInventoryPurgeService purge, CancellationToken ct) =>
        purge.ResetAsync(request, ct);

    /// <summary>Batches with stock (<paramref name="includeEmpty"/> adds the empty ones). Buying prices only with inventory.costs.view.</summary>
    [HttpGet(ApiRoutes.Inventory.ProductBatches)]
    public Task<IReadOnlyList<BatchDto>> Batches(long id, [FromQuery] bool includeEmpty, CancellationToken ct) =>
        catalog.GetBatchesAsync(id, includeEmpty, ct);
}

/// <summary>Stock receipts, adjustments, movement card and the opening-stock import.</summary>
[HasPermission(Permissions.Inventory.View)]
public sealed class StockController(IStockService stock, IOpeningStockImportService import) : ApiControllerBase
{
    [HttpGet(ApiRoutes.Inventory.Receipts)]
    public Task<PagedResult<StockReceiptDto>> Receipts([FromQuery] StockReceiptQuery query, CancellationToken ct) => stock.GetReceiptsAsync(query, ct);

    [HttpGet(ApiRoutes.Inventory.Receipt)]
    public Task<StockReceiptDto> Receipt(long id, CancellationToken ct) => stock.GetReceiptAsync(id, ct);

    [HasPermission(Permissions.Inventory.ReceiptsCreate)]
    [HttpPost(ApiRoutes.Inventory.Receipts)]
    public Task<StockReceiptDto> CreateReceipt(CreateStockReceiptRequest request, CancellationToken ct) => stock.CreateReceiptAsync(request, ct);

    [HttpGet(ApiRoutes.Inventory.Adjustments)]
    public Task<PagedResult<StockAdjustmentDto>> Adjustments([FromQuery] StockAdjustmentQuery query, CancellationToken ct) =>
        stock.GetAdjustmentsAsync(query, ct);

    [HttpGet(ApiRoutes.Inventory.Adjustment)]
    public Task<StockAdjustmentDto> Adjustment(long id, CancellationToken ct) => stock.GetAdjustmentAsync(id, ct);

    [HasPermission(Permissions.Inventory.AdjustmentsRequest)]
    [HttpPost(ApiRoutes.Inventory.Adjustments)]
    public Task<StockAdjustmentDto> RequestAdjustment(CreateStockAdjustmentRequest request, CancellationToken ct) =>
        stock.RequestAdjustmentAsync(request, ct);

    [HasPermission(Permissions.Inventory.AdjustmentsApprove)]
    [HttpPost(ApiRoutes.Inventory.AdjustmentApprove)]
    public Task<StockAdjustmentDto> Approve(long id, DecideAdjustmentRequest request, CancellationToken ct) =>
        stock.ApproveAdjustmentAsync(id, request, ct);

    [HasPermission(Permissions.Inventory.AdjustmentsApprove)]
    [HttpPost(ApiRoutes.Inventory.AdjustmentReject)]
    public Task<StockAdjustmentDto> Reject(long id, DecideAdjustmentRequest request, CancellationToken ct) =>
        stock.RejectAdjustmentAsync(id, request, ct);

    [HttpGet(ApiRoutes.Inventory.ProductMovements)]
    public Task<ProductMovementCardDto> Movements(long id, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        stock.GetMovementCardAsync(id, from, to, ct);

    [HasPermission(Permissions.Inventory.ReceiptsCreate)]
    [HttpPost(ApiRoutes.Inventory.OpeningValidate)]
    public Task<OpeningStockImportResult> ValidateOpening(OpeningStockImportRequest request, CancellationToken ct) =>
        import.ValidateAsync(request.Rows, ct);

    [HasPermission(Permissions.Inventory.ReceiptsCreate)]
    [HttpPost(ApiRoutes.Inventory.OpeningImport)]
    public Task<OpeningStockImportResult> ImportOpening(OpeningStockImportRequest request, CancellationToken ct) =>
        import.ImportAsync(request, ct);
}

/// <summary>Inventory reports and the expiry warning setting.</summary>
[HasPermission(Permissions.Inventory.View)]
public sealed class InventoryReportsController(IInventoryReportService reports) : ApiControllerBase
{
    [HttpGet(ApiRoutes.Inventory.StockReport)]
    public Task<IReadOnlyList<StockListRowDto>> Stock([FromQuery] bool includeInactive, CancellationToken ct) =>
        reports.GetStockListAsync(includeInactive, ct);

    [HttpGet(ApiRoutes.Inventory.ExpiringReport)]
    public Task<IReadOnlyList<ExpiringBatchDto>> Expiring([FromQuery] int? withinDays, CancellationToken ct) =>
        reports.GetExpiringAsync(withinDays, ct);

    [HttpGet(ApiRoutes.Inventory.LowStockReport)]
    public Task<IReadOnlyList<LowStockRowDto>> LowStock(CancellationToken ct) => reports.GetLowStockAsync(ct);

    [HttpGet(ApiRoutes.Inventory.Settings)]
    public Task<InventorySettingsDto> Settings(CancellationToken ct) => reports.GetSettingsAsync(ct);

    [HasPermission(Permissions.Administration.Settings)]
    [HttpPut(ApiRoutes.Inventory.Settings)]
    public Task<InventorySettingsDto> UpdateSettings(InventorySettingsDto request, CancellationToken ct) =>
        reports.UpdateSettingsAsync(request, ct);
}
