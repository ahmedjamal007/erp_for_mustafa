using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Domain.Inventory;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Inventory;

public interface IInventoryReportService
{
    /// <summary>Every product with its quantity and value (cost value only for users who may see costs).</summary>
    Task<IReadOnlyList<StockListRowDto>> GetStockListAsync(bool includeInactive, CancellationToken cancellationToken = default);

    /// <summary>Batches with stock that are expired or expire within the warning period (or <paramref name="withinDays"/>).</summary>
    Task<IReadOnlyList<ExpiringBatchDto>> GetExpiringAsync(int? withinDays, CancellationToken cancellationToken = default);

    /// <summary>Active products whose quantity is at or below their minimum (minimum &gt; 0).</summary>
    Task<IReadOnlyList<LowStockRowDto>> GetLowStockAsync(CancellationToken cancellationToken = default);

    Task<InventorySettingsDto> GetSettingsAsync(CancellationToken cancellationToken = default);
    Task<InventorySettingsDto> UpdateSettingsAsync(InventorySettingsDto request, CancellationToken cancellationToken = default);
}

internal sealed class InventoryReportService(IApplicationDbContext db, IPermissionChecker permissions, InventoryClock clock)
    : IInventoryReportService
{
    public async Task<IReadOnlyList<StockListRowDto>> GetStockListAsync(bool includeInactive, CancellationToken cancellationToken = default)
    {
        var seeCosts = await permissions.HasAsync(Permissions.Inventory.CostsView, cancellationToken);
        var rows = await db.Products.AsNoTracking()
            .Where(p => includeInactive || p.IsActive)
            .OrderBy(p => p.NameAr)
            .Select(p => new
            {
                p.Id, p.Code, p.NameAr, p.NameEn, Category = p.Category == null ? null : p.Category.NameAr, p.RetailPriceSdg, p.IsActive,
                Quantity = p.Batches.Sum(b => (int?)b.QuantityOnHand) ?? 0,
                Cost = p.Batches.Sum(b => (decimal?)(b.QuantityOnHand * b.UnitCostSdg)) ?? 0,
            })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => new StockListRowDto(r.Id, r.Code, r.NameAr, r.NameEn, r.Category, r.Quantity, r.RetailPriceSdg,
            r.Quantity * r.RetailPriceSdg, seeCosts ? r.Cost : null, r.IsActive))];
    }

    public async Task<IReadOnlyList<ExpiringBatchDto>> GetExpiringAsync(int? withinDays, CancellationToken cancellationToken = default)
    {
        var warningDays = withinDays ?? await clock.ExpiryWarningDaysAsync(cancellationToken);
        if (warningDays is < 0 or > InventorySettings.MaxExpiryWarningDays)
            throw new ValidationException("WithinDays", $"Enter 0 to {InventorySettings.MaxExpiryWarningDays} days.");
        var today = clock.Today;
        var limit = today.AddDays(warningDays);
        var rows = await db.StockBatches.AsNoTracking()
            .Where(b => b.QuantityOnHand > 0 && b.ExpiryDate <= limit)
            .OrderBy(b => b.ExpiryDate).ThenBy(b => b.Product!.NameAr)
            .Select(b => new { b.ProductId, b.Product!.Code, b.Product.NameAr, b.BatchNo, b.ExpiryDate, b.QuantityOnHand })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => new ExpiringBatchDto(r.ProductId, r.Code, r.NameAr, r.BatchNo, r.ExpiryDate,
            r.ExpiryDate.DayNumber - today.DayNumber, r.QuantityOnHand,
            r.ExpiryDate < today ? ExpiryStateDto.Expired : ExpiryStateDto.ExpiringSoon))];
    }

    public async Task<IReadOnlyList<LowStockRowDto>> GetLowStockAsync(CancellationToken cancellationToken = default)
    {
        var rows = await db.Products.AsNoTracking()
            .Where(p => p.IsActive && p.MinStockQty > 0)
            .Select(p => new
            {
                p.Id, p.Code, p.NameAr, Category = p.Category == null ? null : p.Category.NameAr, p.MinStockQty,
                Quantity = p.Batches.Sum(b => (int?)b.QuantityOnHand) ?? 0,
            })
            .Where(p => p.Quantity <= p.MinStockQty)
            .OrderBy(p => p.Quantity).ThenBy(p => p.NameAr)
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => new LowStockRowDto(r.Id, r.Code, r.NameAr, r.Category, r.Quantity, r.MinStockQty))];
    }

    public async Task<InventorySettingsDto> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        var settings = await LoadSettingsAsync(cancellationToken);
        return new InventorySettingsDto(settings.ExpiryWarningDays, settings.Version);
    }

    public async Task<InventorySettingsDto> UpdateSettingsAsync(InventorySettingsDto request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ExpiryWarningDays is < 0 or > InventorySettings.MaxExpiryWarningDays)
            throw new ValidationException("ExpiryWarningDays", $"Enter 0 to {InventorySettings.MaxExpiryWarningDays} days.");
        var settings = await LoadSettingsAsync(cancellationToken);
        if (settings.Version != request.Version)
            throw new ConflictException("The inventory settings were changed by another user. Reload them and try again.");
        settings.ExpiryWarningDays = request.ExpiryWarningDays;
        await db.SaveChangesAsync(cancellationToken);
        return new InventorySettingsDto(settings.ExpiryWarningDays, settings.Version);
    }

    private async Task<InventorySettings> LoadSettingsAsync(CancellationToken cancellationToken)
    {
        var settings = await db.InventorySettings.FirstOrDefaultAsync(s => s.Id == InventorySettings.SingletonId, cancellationToken);
        if (settings is not null) return settings;
        // Normally created at start-up; created here if missing. The fixed key prevents a second row.
        settings = new InventorySettings { Id = InventorySettings.SingletonId };
        db.InventorySettings.Add(settings);
        await db.SaveChangesAsync(cancellationToken);
        return settings;
    }
}
