namespace MedicalTrading.Reporting.Excel;

/// <summary>One column of an export: header text, how to read the value, optional Excel number format.</summary>
public sealed record ExcelColumn<T>(string Header, Func<T, object?> Value, string? NumberFormat = null)
{
    public const string Money = "#,##0.00";
    public const string Quantity = "#,##0.###";
    public const string Date = "yyyy-mm-dd";
    public const string DateTime = "yyyy-mm-dd hh:mm";
}

public sealed record ExcelExportOptions
{
    /// <summary>Printed above the table (e.g. "Inventory valuation").</summary>
    public string? Title { get; init; }
    /// <summary>Second line (e.g. filters or date range).</summary>
    public string? Subtitle { get; init; }
    /// <summary>Right-to-left sheet for Arabic reports.</summary>
    public bool RightToLeft { get; init; }
}
