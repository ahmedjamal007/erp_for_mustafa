using System.Globalization;
using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Domain.Common;
using MedicalTrading.Domain.Inventory;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Inventory;

public interface IOpeningStockImportService
{
    /// <summary>Checks every row and reports all errors; saves nothing.</summary>
    Task<OpeningStockImportResult> ValidateAsync(IReadOnlyList<OpeningStockRow> rows, CancellationToken cancellationToken = default);

    /// <summary>All or nothing: when every row is valid, creates the new products and one Opening receipt (plan 06 §5).</summary>
    Task<OpeningStockImportResult> ImportAsync(OpeningStockImportRequest request, CancellationToken cancellationToken = default);
}

internal sealed class OpeningStockImportService(
    IApplicationDbContext db,
    IDbLocks locks,
    NumberSequences sequences,
    StockService stock,
    IPermissionChecker permissions,
    InventoryClock clock) : IOpeningStockImportService
{
    public const int MaxRows = 10_000;

    private static readonly string[] DateFormats = ["yyyy-MM-dd", "d/M/yyyy", "dd/MM/yyyy", "d-M-yyyy", "dd-MM-yyyy", "yyyy/MM/dd"];

    /// <summary>A checked row. <see cref="ProductId"/> is null for a new product, identified by <see cref="NewProductKey"/>.</summary>
    private sealed record ParsedRow(
        int RowNumber, long? ProductId, string? NewProductKey, string? Barcode, string? NameAr, string? NameEn, string? Category,
        decimal RetailPrice, string BatchNo, DateOnly? Expiry, int Quantity, decimal UnitCost);

    public async Task<OpeningStockImportResult> ValidateAsync(IReadOnlyList<OpeningStockRow> rows, CancellationToken cancellationToken = default)
    {
        var (parsed, errors) = await ParseAsync(rows, cancellationToken);
        return new OpeningStockImportResult(errors.Count == 0, rows?.Count ?? 0, CountNewProducts(parsed), errors, null);
    }

    public async Task<OpeningStockImportResult> ImportAsync(OpeningStockImportRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var done = await db.StockReceipts.Where(r => r.RequestId == request.RequestId).Select(r => r.Number).FirstOrDefaultAsync(cancellationToken);
        if (done is not null)
            return new OpeningStockImportResult(true, request.Rows.Count, 0, [], done);

        var (parsed, errors) = await ParseAsync(request.Rows, cancellationToken);
        var newProducts = CountNewProducts(parsed);
        if (errors.Count > 0)
            return new OpeningStockImportResult(false, request.Rows.Count, newProducts, errors, null);
        if (newProducts > 0 && !await permissions.HasAsync(Permissions.Inventory.ProductsManage, cancellationToken))
            throw new ForbiddenException("The file contains new products, and you are not allowed to add products.");

        await using var transaction = await locks.BeginAsync(cancellationToken);

        // 1. Categories and products that do not exist yet (one product per new barcode / name).
        var categories = await db.ProductCategories.ToDictionaryAsync(c => c.NameAr, StringComparer.OrdinalIgnoreCase, cancellationToken);
        var created = new Dictionary<string, Product>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in parsed.Where(r => r.ProductId is null))
        {
            if (created.ContainsKey(row.NewProductKey!)) continue;
            ProductCategory? category = null;
            if (row.Category is { } name && !categories.TryGetValue(name, out category))
            {
                category = new ProductCategory { NameAr = name };
                categories[name] = category;
                db.ProductCategories.Add(category);
            }
            var product = new Product
            {
                Code = Product.FormatCode(await sequences.NextAsync(NumberSequence.Product, cancellationToken)),
                Barcode = row.Barcode,
                NameAr = row.NameAr!,
                NameEn = row.NameEn,
                Category = category,
                RetailPriceSdg = row.RetailPrice,
                // A new product has an expiry date when its rows give one (all its rows must agree).
                HasExpiry = row.Expiry is not null,
            };
            db.Products.Add(product);
            created[row.NewProductKey!] = product;
        }
        await db.SaveChangesAsync(cancellationToken);

        // 2. One Opening receipt for every row.
        var receipt = await stock.CreateReceiptCoreAsync(new CreateStockReceiptRequest(
            clock.Today, "Opening stock import", [.. parsed.Select(r => new StockReceiptLineInput(
                r.ProductId ?? created[r.NewProductKey!].Id, r.BatchNo, r.Expiry, r.Quantity, r.UnitCost, r.RetailPrice))],
            request.RequestId, StockReceiptKindDto.Opening), cancellationToken);

        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return new OpeningStockImportResult(true, request.Rows.Count, created.Count, [], receipt.Number);
    }

    private static int CountNewProducts(IEnumerable<ParsedRow> rows) =>
        rows.Where(r => r.ProductId is null).Select(r => r.NewProductKey).Distinct(StringComparer.OrdinalIgnoreCase).Count();

    private async Task<(List<ParsedRow> Rows, List<ImportRowError> Errors)> ParseAsync(IReadOnlyList<OpeningStockRow> rows, CancellationToken cancellationToken)
    {
        var errors = new List<ImportRowError>();
        var parsed = new List<ParsedRow>();
        if (rows is null || rows.Count == 0)
        {
            errors.Add(new ImportRowError(0, "The file has no rows."));
            return (parsed, errors);
        }
        if (rows.Count > MaxRows)
        {
            errors.Add(new ImportRowError(0, $"The file has {rows.Count} rows; at most {MaxRows} can be imported at once."));
            return (parsed, errors);
        }

        var codes = rows.Select(r => Text.Clean(r.ProductCode)).OfType<string>().Distinct().ToList();
        var barcodes = rows.Select(r => Text.Clean(r.Barcode)).OfType<string>().Distinct().ToList();
        var byCode = await db.Products.AsNoTracking().Where(p => codes.Contains(p.Code))
            .Select(p => new { p.Id, p.Code, p.IsActive, p.HasExpiry, p.RetailPriceSdg }).ToDictionaryAsync(p => p.Code, StringComparer.OrdinalIgnoreCase, cancellationToken);
        var byBarcode = await db.Products.AsNoTracking().Where(p => p.Barcode != null && barcodes.Contains(p.Barcode))
            .Select(p => new { p.Id, Barcode = p.Barcode!, p.IsActive, p.HasExpiry, p.RetailPriceSdg }).ToDictionaryAsync(p => p.Barcode, StringComparer.OrdinalIgnoreCase, cancellationToken);
        var seen = new HashSet<(string, string, DateOnly?)>();
        var newProductHasExpiry = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows)
        {
            var problems = new List<string>();
            var code = Text.Clean(row.ProductCode);
            var barcode = Text.Clean(row.Barcode);
            var nameAr = Text.Clean(row.NameAr);
            long? productId = null;
            string? newKey = null;
            decimal retail = 0;
            bool? hasExpiry = null; // known for existing products

            if (code is not null)
            {
                if (byCode.TryGetValue(code, out var p)) { productId = p.Id; hasExpiry = p.HasExpiry; retail = p.RetailPriceSdg; if (!p.IsActive) problems.Add($"product {code} is disabled"); }
                else problems.Add($"no product has the code {code}");
            }
            else if (barcode is not null && byBarcode.TryGetValue(barcode, out var b))
            {
                productId = b.Id;
                hasExpiry = b.HasExpiry;
                retail = b.RetailPriceSdg;
                if (!b.IsActive) problems.Add($"the product with barcode {barcode} is disabled");
            }
            else
            {
                // A new product: needs its name and retail price.
                if (nameAr is null) problems.Add("new product: enter the Arabic name (or an existing code / barcode)");
                else if (nameAr.Length > Product.NameMaxLength) problems.Add($"the name must be at most {Product.NameMaxLength} characters");
                if (barcode is { Length: > Product.BarcodeMaxLength }) problems.Add("the barcode is too long");
                if (!TryDecimal(row.RetailPrice, out retail) || retail <= 0) problems.Add("new product: enter the retail price (above zero)");
                if (Text.Clean(row.Category) is { Length: > ProductCategory.NameMaxLength }) problems.Add("the category name is too long");
                newKey = barcode ?? nameAr;
            }

            // Plan 12 §2: every line has a selling price. For an existing product a price in the row replaces the product's price;
            // an empty cell keeps it, but then the product must already have one.
            if (productId is not null && Text.Clean(row.RetailPrice) is { } retailText)
            {
                if (!TryDecimal(retailText, out retail) || retail <= 0) problems.Add("enter a retail price above zero (or leave it empty to keep the product's price)");
            }
            else if (productId is not null && retail <= 0) problems.Add("this product has no retail price yet: enter it in the row");
            if (retail > Product.MaxPrice || decimal.Round(retail, 2) != retail) problems.Add("the retail price is not valid (at most 2 decimal places)");

            var batchNo = Text.Clean(row.BatchNo) ?? "";
            if (batchNo.Length > StockBatch.BatchNoMaxLength) problems.Add("the batch number is too long");
            DateOnly? expiry = null;
            if (Text.Clean(row.ExpiryDate) is { } expiryText)
            {
                if (DateOnly.TryParseExact(expiryText, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedExpiry))
                    expiry = parsedExpiry;
                else
                    problems.Add("the expiry date is not a date (for example 2027-06-30; leave it empty for items without expiry)");
            }
            else if (hasExpiry == true)
            {
                problems.Add("enter the expiry date: this product has an expiry date");
            }
            if (hasExpiry == false && expiry is not null)
                problems.Add("this product has no expiry date: leave the expiry empty");
            if (newKey is not null && Text.Clean(row.ExpiryDate) is var given && (given is null || expiry is not null))
            {
                // Every row of the same new product must agree on whether it has an expiry date.
                if (newProductHasExpiry.TryGetValue(newKey, out var first) && first != (expiry is not null))
                    problems.Add("rows of the same new product must all have an expiry date, or all leave it empty");
                else newProductHasExpiry.TryAdd(newKey, expiry is not null);
            }
            if (!int.TryParse(Text.Clean(row.Quantity), NumberStyles.Integer | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var quantity)
                || quantity <= 0 || quantity > StockService.MaxQuantity)
                problems.Add("enter a whole quantity greater than zero");
            if (!TryDecimal(row.UnitCost, out var cost) || cost < 0 || cost > Product.MaxPrice) problems.Add("enter the buying price");

            if (problems.Count == 0 && !seen.Add((productId?.ToString(CultureInfo.InvariantCulture) ?? "new:" + newKey!.ToUpperInvariant(), batchNo.ToUpperInvariant(), expiry)))
                problems.Add("the same product, batch and expiry appear in an earlier row");

            if (problems.Count > 0)
                errors.Add(new ImportRowError(row.RowNumber, string.Join("; ", problems)));
            else
                parsed.Add(new ParsedRow(row.RowNumber, productId, newKey, barcode, nameAr, Text.Clean(row.NameEn), Text.Clean(row.Category),
                    retail, batchNo, expiry, quantity, decimal.Round(cost, 4)));
        }
        return (parsed, errors);
    }

    private static bool TryDecimal(string? text, out decimal value) =>
        decimal.TryParse(Text.Clean(text), NumberStyles.Number, CultureInfo.InvariantCulture, out value);
}
