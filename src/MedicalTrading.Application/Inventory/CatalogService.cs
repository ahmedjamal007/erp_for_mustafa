using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Domain.Common;
using MedicalTrading.Domain.Inventory;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Inventory;

public interface ICatalogService
{
    Task<IReadOnlyList<CategoryDto>> GetCategoriesAsync(bool includeInactive, CancellationToken cancellationToken = default);
    Task<CategoryDto> CreateCategoryAsync(SaveCategoryRequest request, CancellationToken cancellationToken = default);
    Task<CategoryDto> UpdateCategoryAsync(long id, SaveCategoryRequest request, CancellationToken cancellationToken = default);

    /// <summary>Search by code, barcode (an exact barcode match comes first) or Arabic/English name.</summary>
    Task<PagedResult<ProductListItemDto>> SearchProductsAsync(ProductQuery query, CancellationToken cancellationToken = default);
    Task<ProductDto> GetProductAsync(long id, CancellationToken cancellationToken = default);
    Task<ProductDto> CreateProductAsync(SaveProductRequest request, CancellationToken cancellationToken = default);
    Task<ProductDto> UpdateProductAsync(long id, SaveProductRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<PriceChangeDto>> GetPriceHistoryAsync(long productId, CancellationToken cancellationToken = default);

    /// <summary>The product's batches, newest expiry last; empty batches only when asked.</summary>
    Task<IReadOnlyList<BatchDto>> GetBatchesAsync(long productId, bool includeEmpty, CancellationToken cancellationToken = default);
}

/// <summary>Product categories and products (plan 06 §3, §6).</summary>
internal sealed class CatalogService(
    IApplicationDbContext db,
    IDbLocks locks,
    NumberSequences sequences,
    IPermissionChecker permissions,
    InventoryClock today) : ICatalogService
{
    // ------------------------------------------------------------ categories

    public async Task<IReadOnlyList<CategoryDto>> GetCategoriesAsync(bool includeInactive, CancellationToken cancellationToken = default) =>
        await db.ProductCategories.AsNoTracking()
            .Where(c => includeInactive || c.IsActive)
            .OrderBy(c => c.NameAr)
            .Select(c => new CategoryDto(c.Id, c.NameAr, c.NameEn, c.IsActive, c.Version))
            .ToListAsync(cancellationToken);

    public async Task<CategoryDto> CreateCategoryAsync(SaveCategoryRequest request, CancellationToken cancellationToken = default)
    {
        var (nameAr, nameEn) = ValidateCategory(request);
        await EnsureUniqueCategoryAsync(nameAr, null, cancellationToken);
        var category = new ProductCategory { NameAr = nameAr, NameEn = nameEn, IsActive = request.IsActive };
        db.ProductCategories.Add(category);
        await db.SaveChangesAsync(cancellationToken);
        return new CategoryDto(category.Id, category.NameAr, category.NameEn, category.IsActive, category.Version);
    }

    public async Task<CategoryDto> UpdateCategoryAsync(long id, SaveCategoryRequest request, CancellationToken cancellationToken = default)
    {
        var (nameAr, nameEn) = ValidateCategory(request);
        var category = await db.ProductCategories.FirstOrDefaultAsync(c => c.Id == id, cancellationToken)
            ?? throw new NotFoundException("Category", id);
        CheckVersion(category, request.Version, "category");
        await EnsureUniqueCategoryAsync(nameAr, id, cancellationToken);
        category.NameAr = nameAr;
        category.NameEn = nameEn;
        category.IsActive = request.IsActive;
        await db.SaveChangesAsync(cancellationToken);
        return new CategoryDto(category.Id, category.NameAr, category.NameEn, category.IsActive, category.Version);
    }

    private static (string NameAr, string? NameEn) ValidateCategory(SaveCategoryRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var nameAr = Text.Clean(request.NameAr);
        var nameEn = Text.Clean(request.NameEn);
        var errors = new Errors();
        if (nameAr is null) errors.Add("NameAr", "Enter the category name.");
        else if (nameAr.Length > ProductCategory.NameMaxLength) errors.Add("NameAr", $"The name must be at most {ProductCategory.NameMaxLength} characters.");
        if (nameEn?.Length > ProductCategory.NameMaxLength) errors.Add("NameEn", $"The name must be at most {ProductCategory.NameMaxLength} characters.");
        errors.ThrowIfAny();
        return (nameAr!, nameEn);
    }

    private async Task EnsureUniqueCategoryAsync(string nameAr, long? exceptId, CancellationToken cancellationToken)
    {
        if (await db.ProductCategories.AnyAsync(c => c.NameAr == nameAr && c.Id != exceptId, cancellationToken))
            throw new ConflictException($"A category named \"{nameAr}\" already exists.");
    }

    // ------------------------------------------------------------ products

    public async Task<PagedResult<ProductListItemDto>> SearchProductsAsync(ProductQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var products = db.Products.AsNoTracking().AsQueryable();
        if (!query.IncludeInactive) products = products.Where(p => p.IsActive);
        if (query.CategoryId is { } categoryId) products = products.Where(p => p.CategoryId == categoryId);

        var search = Text.Clean(query.Search);
        if (search is not null)
            products = products.Where(p => p.Code == search || p.Barcode == search
                || p.NameAr.Contains(search) || (p.NameEn != null && p.NameEn.Contains(search)) || p.Code.Contains(search));

        var total = await products.CountAsync(cancellationToken);
        var warningDays = await today.ExpiryWarningDaysAsync(cancellationToken);
        var date = today.Today;
        var soonLimit = date.AddDays(warningDays);

        // A scanned barcode or a typed code lands first.
        var ordered = search is null
            ? products.OrderBy(p => p.NameAr)
            : products.OrderByDescending(p => p.Barcode == search || p.Code == search).ThenBy(p => p.NameAr);
        var rows = await ordered
            .Skip(query.Skip).Take(query.Take)
            .Select(p => new
            {
                p.Id, p.Code, p.Barcode, p.NameAr, p.NameEn, p.CategoryId,
                CategoryName = p.Category == null ? null : p.Category.NameAr,
                p.RetailPriceSdg, p.MinStockQty, p.IsActive,
                Quantity = p.Batches.Sum(b => (int?)b.QuantityOnHand) ?? 0,
                p.HasExpiry,
                NearestExpiry = p.Batches.Where(b => b.QuantityOnHand > 0 && b.ExpiryDate != StockBatch.NoExpiry).Min(b => (DateOnly?)b.ExpiryDate),
            })
            .ToListAsync(cancellationToken);

        return new PagedResult<ProductListItemDto>(
            [.. rows.Select(r => new ProductListItemDto(r.Id, r.Code, r.Barcode, r.NameAr, r.NameEn, r.CategoryId, r.CategoryName,
                r.RetailPriceSdg, r.Quantity, r.MinStockQty, r.IsActive, r.NearestExpiry,
                r.NearestExpiry is not { } e ? ExpiryStateDto.Ok : e < date ? ExpiryStateDto.Expired : e <= soonLimit ? ExpiryStateDto.ExpiringSoon : ExpiryStateDto.Ok,
                r.HasExpiry))],
            query.Page, query.Take, total);
    }

    public async Task<ProductDto> GetProductAsync(long id, CancellationToken cancellationToken = default)
    {
        var product = await db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, cancellationToken)
            ?? throw new NotFoundException("Product", id);
        return await ToDtoAsync(product, cancellationToken);
    }

    public async Task<ProductDto> CreateProductAsync(SaveProductRequest request, CancellationToken cancellationToken = default)
    {
        var input = await ValidateProductAsync(request, null, cancellationToken);
        await using var transaction = await locks.BeginAsync(cancellationToken);
        var product = new Product
        {
            Code = Product.FormatCode(await sequences.NextAsync(NumberSequence.Product, cancellationToken)),
            Barcode = input.Barcode,
            NameAr = input.NameAr,
            NameEn = input.NameEn,
            CategoryId = request.CategoryId,
            Manufacturer = input.Manufacturer,
            RetailPriceSdg = request.RetailPriceSdg,
            MinStockQty = request.MinStockQty,
            Notes = input.Notes,
            IsActive = request.IsActive,
            HasExpiry = request.HasExpiry,
        };
        db.Products.Add(product);
        await db.SaveChangesAsync(cancellationToken);
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return await ToDtoAsync(product, cancellationToken);
    }

    public async Task<ProductDto> UpdateProductAsync(long id, SaveProductRequest request, CancellationToken cancellationToken = default)
    {
        var input = await ValidateProductAsync(request, id, cancellationToken);
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == id, cancellationToken)
            ?? throw new NotFoundException("Product", id);
        CheckVersion(product, request.Version, "product");

        if (product.RetailPriceSdg != request.RetailPriceSdg)
        {
            db.ProductPriceChanges.Add(new ProductPriceChange
            {
                ProductId = product.Id,
                OldPriceSdg = product.RetailPriceSdg,
                NewPriceSdg = request.RetailPriceSdg,
                Reason = Text.Clean(request.PriceChangeReason) is { } reason && reason.Length > ProductPriceChange.ReasonMaxLength
                    ? reason[..ProductPriceChange.ReasonMaxLength]
                    : Text.Clean(request.PriceChangeReason),
            });
        }

        product.Barcode = input.Barcode;
        product.NameAr = input.NameAr;
        product.NameEn = input.NameEn;
        product.CategoryId = request.CategoryId;
        product.Manufacturer = input.Manufacturer;
        product.RetailPriceSdg = request.RetailPriceSdg;
        product.MinStockQty = request.MinStockQty;
        product.Notes = input.Notes;
        product.IsActive = request.IsActive;
        product.HasExpiry = request.HasExpiry;
        await db.SaveChangesAsync(cancellationToken);
        return await ToDtoAsync(product, cancellationToken);
    }

    public async Task<IReadOnlyList<PriceChangeDto>> GetPriceHistoryAsync(long productId, CancellationToken cancellationToken = default) =>
        await (from c in db.ProductPriceChanges.AsNoTracking()
               where c.ProductId == productId
               join u in db.Users.IgnoreQueryFilters().AsNoTracking() on c.CreatedByUserId equals u.Id into users
               from u in users.DefaultIfEmpty()
               orderby c.CreatedAtUtc descending, c.Id descending
               select new PriceChangeDto(c.CreatedAtUtc, c.OldPriceSdg, c.NewPriceSdg, c.Reason, u == null ? null : u.FullName))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<BatchDto>> GetBatchesAsync(long productId, bool includeEmpty, CancellationToken cancellationToken = default)
    {
        if (!await db.Products.AnyAsync(p => p.Id == productId, cancellationToken))
            throw new NotFoundException("Product", productId);
        var seeCosts = await permissions.HasAsync(Permissions.Inventory.CostsView, cancellationToken);
        var warningDays = await today.ExpiryWarningDaysAsync(cancellationToken);
        var date = today.Today;
        var batches = await db.StockBatches.AsNoTracking()
            .Where(b => b.ProductId == productId && (includeEmpty || b.QuantityOnHand > 0))
            .OrderBy(b => b.ExpiryDate).ThenBy(b => b.BatchNo)
            .ToListAsync(cancellationToken);
        return [.. batches.Select(b => new BatchDto(b.Id, b.ProductId, b.BatchNo, StockBatch.Shown(b.ExpiryDate), b.QuantityOnHand,
            seeCosts ? b.UnitCostSdg : null, (ExpiryStateDto)b.StateOn(date, warningDays)))];
    }

    // ------------------------------------------------------------ helpers

    private sealed record ProductInput(string? Barcode, string NameAr, string? NameEn, string? Manufacturer, string? Notes);

    private async Task<ProductInput> ValidateProductAsync(SaveProductRequest request, long? productId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var barcode = Text.Clean(request.Barcode);
        var nameAr = Text.Clean(request.NameAr);
        var nameEn = Text.Clean(request.NameEn);
        var manufacturer = Text.Clean(request.Manufacturer);
        var notes = Text.Clean(request.Notes);

        var errors = new Errors();
        if (nameAr is null) errors.Add("NameAr", "Enter the Arabic product name.");
        else if (nameAr.Length > Product.NameMaxLength) errors.Add("NameAr", $"The name must be at most {Product.NameMaxLength} characters.");
        if (nameEn?.Length > Product.NameMaxLength) errors.Add("NameEn", $"The name must be at most {Product.NameMaxLength} characters.");
        if (barcode is not null && (barcode.Length > Product.BarcodeMaxLength || barcode.Any(char.IsWhiteSpace)))
            errors.Add("Barcode", $"The barcode must be at most {Product.BarcodeMaxLength} characters, without spaces.");
        if (manufacturer?.Length > Product.ManufacturerMaxLength)
            errors.Add("Manufacturer", $"The manufacturer must be at most {Product.ManufacturerMaxLength} characters.");
        if (notes?.Length > Product.NotesMaxLength) errors.Add("Notes", $"Notes must be at most {Product.NotesMaxLength} characters.");
        if (request.RetailPriceSdg < 0 || request.RetailPriceSdg > Product.MaxPrice) errors.Add("RetailPriceSdg", "Enter a valid retail price.");
        else if (decimal.Round(request.RetailPriceSdg, 2) != request.RetailPriceSdg) errors.Add("RetailPriceSdg", "The price can have at most 2 decimal places.");
        if (request.MinStockQty < 0) errors.Add("MinStockQty", "The minimum quantity cannot be negative.");
        errors.ThrowIfAny();

        if (request.CategoryId is { } categoryId
            && !await db.ProductCategories.AnyAsync(c => c.Id == categoryId && (c.IsActive || db.Products.Any(p => p.Id == productId && p.CategoryId == categoryId)), cancellationToken))
            throw new ValidationException("CategoryId", "Choose an active category.");
        if (barcode is not null && await db.Products.AnyAsync(p => p.Barcode == barcode && p.Id != productId, cancellationToken))
            throw new ConflictException($"Another product already has the barcode {barcode}.");

        return new ProductInput(barcode, nameAr!, nameEn, manufacturer, notes);
    }

    private async Task<ProductDto> ToDtoAsync(Product p, CancellationToken cancellationToken)
    {
        var quantity = await db.StockBatches.Where(b => b.ProductId == p.Id).SumAsync(b => (int?)b.QuantityOnHand, cancellationToken) ?? 0;
        return new ProductDto(p.Id, p.Code, p.Barcode, p.NameAr, p.NameEn, p.CategoryId, p.Manufacturer, p.RetailPriceSdg,
            p.MinStockQty, p.Notes, p.IsActive, quantity, p.Version, p.HasExpiry);
    }

    private static void CheckVersion(AuditableEntity entity, int version, string what)
    {
        if (entity.Version != version)
            throw new ConflictException($"This {what} was modified by another user after you opened it. Reload it and apply your changes again.");
    }
}

/// <summary>Today's date on the Main Computer and the expiry warning setting.</summary>
internal sealed class InventoryClock(IApplicationDbContext db, TimeProvider clock)
{
    public DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(clock.GetUtcNow().UtcDateTime, clock.LocalTimeZone));

    public DateTime UtcNow => clock.GetUtcNow().UtcDateTime;

    /// <summary>The UTC instant at which a local calendar day starts.</summary>
    public DateTime DayStartUtc(DateOnly day)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (clock.LocalTimeZone.IsInvalidTime(local)) local = local.AddMinutes(30);
        return TimeZoneInfo.ConvertTimeToUtc(local, clock.LocalTimeZone);
    }

    public async Task<int> ExpiryWarningDaysAsync(CancellationToken cancellationToken) =>
        await db.InventorySettings.AsNoTracking().Select(s => (int?)s.ExpiryWarningDays).FirstOrDefaultAsync(cancellationToken)
        ?? InventorySettings.DefaultExpiryWarningDays;
}

/// <summary>Collects validation errors per field.</summary>
internal sealed class Errors
{
    private readonly Dictionary<string, List<string>> _errors = [];

    public int Count => _errors.Count;

    public void Add(string field, string message)
    {
        if (!_errors.TryGetValue(field, out var list)) _errors[field] = list = [];
        list.Add(message);
    }

    public void ThrowIfAny()
    {
        if (_errors.Count > 0)
            throw new ValidationException(_errors.ToDictionary(e => e.Key, e => e.Value.ToArray()));
    }
}

internal static class Text
{
    public static string? Clean(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }
}
