using MedicalTrading.Domain.Common;

namespace MedicalTrading.Domain.Inventory;

/// <summary>A product group (one level, plan 06 §9 I4).</summary>
public class ProductCategory : AuditableEntity
{
    public const int NameMaxLength = 100;

    public required string NameAr { get; set; }
    public string? NameEn { get; set; }
    public bool IsActive { get; set; } = true;
}

/// <summary>
/// What is sold, counted in pieces (PCS). A product has no quantity of its own: all stock lives in its
/// <see cref="StockBatch"/>es. Never deleted once used; disabled instead (plan 06 §9 I22).
/// </summary>
public class Product : AuditableEntity
{
    public const int CodeMaxLength = 20;
    public const int BarcodeMaxLength = 64;
    public const int NameMaxLength = 200;
    public const int ManufacturerMaxLength = 150;
    public const int NotesMaxLength = 1000;
    public const decimal MaxPrice = 1_000_000_000m;

    /// <summary>Numbered automatically, e.g. P000123.</summary>
    public required string Code { get; set; }

    /// <summary>The manufacturer's barcode (optional, unique when set).</summary>
    public string? Barcode { get; set; }

    public required string NameAr { get; set; }
    public string? NameEn { get; set; }
    public long? CategoryId { get; set; }
    public ProductCategory? Category { get; set; }
    public string? Manufacturer { get; set; }

    /// <summary>The selling price used by POS, in SDG.</summary>
    public decimal RetailPriceSdg { get; set; }

    /// <summary>Below this total quantity the product appears in the low-stock report (0 = no alert).</summary>
    public int MinStockQty { get; set; }

    public string? Notes { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Whether stock of this product carries an expiry date (client, 2026-12-15). When true an expiry date is required on
    /// every receipt; when false it is never asked and its batches have <see cref="StockBatch.NoExpiry"/>.
    /// </summary>
    public bool HasExpiry { get; set; } = true;

    public ICollection<StockBatch> Batches { get; set; } = [];

    public static string FormatCode(long number) => "P" + number.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>History of retail price changes (plan 06 §9 I8). Append-only.</summary>
public class ProductPriceChange : AuditableEntity
{
    public const int ReasonMaxLength = 200;

    public long ProductId { get; set; }
    public decimal OldPriceSdg { get; set; }
    public decimal NewPriceSdg { get; set; }
    public string? Reason { get; set; }
}

/// <summary>Inventory options (one row). Edited in Settings → Inventory.</summary>
public class InventorySettings : AuditableEntity
{
    public const long SingletonId = 1;
    public const int DefaultExpiryWarningDays = 90;
    public const int MaxExpiryWarningDays = 730;

    /// <summary>A batch expiring within this many days is "expiring soon".</summary>
    public int ExpiryWarningDays { get; set; } = DefaultExpiryWarningDays;
}
