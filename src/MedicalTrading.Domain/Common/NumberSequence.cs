namespace MedicalTrading.Domain.Common;

/// <summary>
/// Gap-free document numbers (SR-000001, ADJ-000001, product codes...). The row is locked while a number is taken,
/// inside the transaction that saves the document, so two users never get the same number.
/// </summary>
public class NumberSequence : Entity
{
    public const int NameMaxLength = 50;

    public const string Product = "Product";
    public const string StockReceipt = "StockReceipt";
    public const string StockAdjustment = "StockAdjustment";
    public const string Customer = "Customer";
    public const string Supplier = "Supplier";

    /// <summary>Sales invoices are numbered per year: "SalesInvoice-2026".</summary>
    public static string SalesInvoice(int year) => "SalesInvoice-" + year.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Yearly numbers of plan 11: purchase invoices, supplier payments, customer debt payments (receipts).</summary>
    public static string PurchaseInvoice(int year) => "PurchaseInvoice-" + year.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public static string SupplierPayment(int year) => "SupplierPayment-" + year.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public static string CustomerPayment(int year) => "CustomerPayment-" + year.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Sales returns (plan 14): "SalesReturn-2026" → RET-2026-000001.</summary>
    public static string SalesReturn(int year) => "SalesReturn-" + year.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public required string Name { get; set; }
    public long NextValue { get; set; } = 1;
}
