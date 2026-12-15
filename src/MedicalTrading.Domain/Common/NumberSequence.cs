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

    public required string Name { get; set; }
    public long NextValue { get; set; } = 1;
}
