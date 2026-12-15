using System.Globalization;
using MedicalTrading.ApiClient.Http;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Inventory;

namespace MedicalTrading.ApiClient.Endpoints;

/// <summary>Products, batches and stock (plan 06).</summary>
public sealed class InventoryApi(ApiConnection api)
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // categories
    public Task<IReadOnlyList<CategoryDto>> GetCategoriesAsync(bool includeInactive = false, CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<CategoryDto>>(ApiRoutes.Inventory.Categories + "?includeInactive=" + Bool(includeInactive), ct);

    public Task<CategoryDto> SaveCategoryAsync(long? id, SaveCategoryRequest request, CancellationToken ct = default) => id is { } existing
        ? api.PutAsync<SaveCategoryRequest, CategoryDto>(ApiRoutes.WithId(ApiRoutes.Inventory.Category, existing), request, ct)
        : api.PostAsync<SaveCategoryRequest, CategoryDto>(ApiRoutes.Inventory.Categories, request, ct);

    // products
    public Task<PagedResult<ProductListItemDto>> SearchProductsAsync(ProductQuery query, CancellationToken ct = default) =>
        api.GetAsync<PagedResult<ProductListItemDto>>(ProductsRoute(query), ct);

    public Task<ProductDto> GetProductAsync(long id, CancellationToken ct = default) =>
        api.GetAsync<ProductDto>(ApiRoutes.WithId(ApiRoutes.Inventory.Product, id), ct);

    public Task<ProductDto> SaveProductAsync(long? id, SaveProductRequest request, CancellationToken ct = default) => id is { } existing
        ? api.PutAsync<SaveProductRequest, ProductDto>(ApiRoutes.WithId(ApiRoutes.Inventory.Product, existing), request, ct)
        : api.PostAsync<SaveProductRequest, ProductDto>(ApiRoutes.Inventory.Products, request, ct);

    public Task<IReadOnlyList<PriceChangeDto>> GetPriceHistoryAsync(long productId, CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<PriceChangeDto>>(ApiRoutes.WithId(ApiRoutes.Inventory.ProductPriceHistory, productId), ct);

    public Task<IReadOnlyList<BatchDto>> GetBatchesAsync(long productId, bool includeEmpty = false, CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<BatchDto>>(ApiRoutes.WithId(ApiRoutes.Inventory.ProductBatches, productId) + "?includeEmpty=" + Bool(includeEmpty), ct);

    public Task<ProductMovementCardDto> GetMovementCardAsync(long productId, DateOnly? from, DateOnly? to, CancellationToken ct = default) =>
        api.GetAsync<ProductMovementCardDto>(ApiRoutes.WithId(ApiRoutes.Inventory.ProductMovements, productId) + DateRange(from, to), ct);

    public Task<PurgeResultDto> DeleteProductsAsync(IReadOnlyList<long> productIds, string confirmation, CancellationToken ct = default) =>
        api.PostAsync<DeleteProductsRequest, PurgeResultDto>(ApiRoutes.Inventory.ProductsDelete, new DeleteProductsRequest(productIds, confirmation), ct);

    public Task<PurgeResultDto> ResetAsync(string confirmation, CancellationToken ct = default) =>
        api.PostAsync<ResetInventoryRequest, PurgeResultDto>(ApiRoutes.Inventory.Reset, new ResetInventoryRequest(confirmation), ct);

    // receipts
    public Task<StockReceiptDto> CreateReceiptAsync(CreateStockReceiptRequest request, CancellationToken ct = default) =>
        api.PostAsync<CreateStockReceiptRequest, StockReceiptDto>(ApiRoutes.Inventory.Receipts, request, ct);

    public Task<PagedResult<StockReceiptDto>> GetReceiptsAsync(DateOnly? from, DateOnly? to, int pageSize = 200, CancellationToken ct = default) =>
        api.GetAsync<PagedResult<StockReceiptDto>>(ApiRoutes.Inventory.Receipts + DateRange(from, to) + Sep(from, to) + "pageSize=" + pageSize.ToString(Inv), ct);

    public Task<StockReceiptDto> GetReceiptAsync(long id, CancellationToken ct = default) =>
        api.GetAsync<StockReceiptDto>(ApiRoutes.WithId(ApiRoutes.Inventory.Receipt, id), ct);

    // adjustments
    public Task<StockAdjustmentDto> RequestAdjustmentAsync(CreateStockAdjustmentRequest request, CancellationToken ct = default) =>
        api.PostAsync<CreateStockAdjustmentRequest, StockAdjustmentDto>(ApiRoutes.Inventory.Adjustments, request, ct);

    public Task<PagedResult<StockAdjustmentDto>> GetAdjustmentsAsync(AdjustmentStatusDto? status, int pageSize = 200, CancellationToken ct = default) =>
        api.GetAsync<PagedResult<StockAdjustmentDto>>(ApiRoutes.Inventory.Adjustments + "?pageSize=" + pageSize.ToString(Inv)
            + (status is { } s ? "&status=" + s : ""), ct);

    public Task<StockAdjustmentDto> ApproveAdjustmentAsync(long id, string? note, int version, CancellationToken ct = default) =>
        api.PostAsync<DecideAdjustmentRequest, StockAdjustmentDto>(ApiRoutes.WithId(ApiRoutes.Inventory.AdjustmentApprove, id), new(note, version), ct);

    public Task<StockAdjustmentDto> RejectAdjustmentAsync(long id, string? note, int version, CancellationToken ct = default) =>
        api.PostAsync<DecideAdjustmentRequest, StockAdjustmentDto>(ApiRoutes.WithId(ApiRoutes.Inventory.AdjustmentReject, id), new(note, version), ct);

    // opening stock
    public Task<OpeningStockImportResult> ValidateOpeningStockAsync(OpeningStockImportRequest request, CancellationToken ct = default) =>
        api.PostAsync<OpeningStockImportRequest, OpeningStockImportResult>(ApiRoutes.Inventory.OpeningValidate, request, ct);

    public Task<OpeningStockImportResult> ImportOpeningStockAsync(OpeningStockImportRequest request, CancellationToken ct = default) =>
        api.PostAsync<OpeningStockImportRequest, OpeningStockImportResult>(ApiRoutes.Inventory.OpeningImport, request, ct);

    // reports and settings
    public Task<IReadOnlyList<StockListRowDto>> GetStockListAsync(bool includeInactive = false, CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<StockListRowDto>>(ApiRoutes.Inventory.StockReport + "?includeInactive=" + Bool(includeInactive), ct);

    public Task<IReadOnlyList<ExpiringBatchDto>> GetExpiringAsync(int? withinDays = null, CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<ExpiringBatchDto>>(ApiRoutes.Inventory.ExpiringReport + (withinDays is { } d ? "?withinDays=" + d.ToString(Inv) : ""), ct);

    public Task<IReadOnlyList<LowStockRowDto>> GetLowStockAsync(CancellationToken ct = default) =>
        api.GetAsync<IReadOnlyList<LowStockRowDto>>(ApiRoutes.Inventory.LowStockReport, ct);

    public Task<InventorySettingsDto> GetSettingsAsync(CancellationToken ct = default) =>
        api.GetAsync<InventorySettingsDto>(ApiRoutes.Inventory.Settings, ct);

    public Task<InventorySettingsDto> UpdateSettingsAsync(InventorySettingsDto request, CancellationToken ct = default) =>
        api.PutAsync<InventorySettingsDto, InventorySettingsDto>(ApiRoutes.Inventory.Settings, request, ct);

    public static string ProductsRoute(ProductQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var parts = new List<string> { "page=" + query.Page.ToString(Inv), "pageSize=" + query.PageSize.ToString(Inv) };
        if (!string.IsNullOrWhiteSpace(query.Search)) parts.Add("search=" + Uri.EscapeDataString(query.Search.Trim()));
        if (query.CategoryId is { } c) parts.Add("categoryId=" + c.ToString(Inv));
        if (query.IncludeInactive) parts.Add("includeInactive=true");
        return ApiRoutes.Inventory.Products + "?" + string.Join('&', parts);
    }

    private static string Bool(bool value) => value ? "true" : "false";

    private static string DateRange(DateOnly? from, DateOnly? to)
    {
        var parts = new List<string>();
        if (from is { } f) parts.Add("from=" + f.ToString("yyyy-MM-dd", Inv));
        if (to is { } t) parts.Add("to=" + t.ToString("yyyy-MM-dd", Inv));
        return parts.Count == 0 ? "" : "?" + string.Join('&', parts);
    }

    private static string Sep(DateOnly? from, DateOnly? to) => from is null && to is null ? "?" : "&";
}
