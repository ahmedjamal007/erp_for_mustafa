using System.Globalization;
using ClosedXML.Excel;

namespace MedicalTrading.Reporting.Excel;

/// <summary>One data row of a sheet: its Excel row number and its cells by column key.</summary>
public sealed record ExcelRow(int RowNumber, IReadOnlyDictionary<string, string?> Cells)
{
    public string? this[string key] => Cells.TryGetValue(key, out var value) ? value : null;
}

/// <summary>
/// Reads the first sheet of an .xlsx as text, for imports that the server then checks. The first non-empty row is the
/// header; a column's key is the header text up to the first space or bracket, so headers can carry a translation,
/// e.g. "ExpiryDate (تاريخ الانتهاء)" → "ExpiryDate". Dates become yyyy-MM-dd, numbers invariant text. Empty rows are skipped.
/// </summary>
public static class ExcelReader
{
    public static IReadOnlyList<ExcelRow> Read(Stream xlsx)
    {
        using var workbook = new XLWorkbook(xlsx);
        var sheet = workbook.Worksheets.First();
        var used = sheet.RangeUsed();
        if (used is null) return [];

        var headerRow = used.FirstRow().RowNumber();
        var columns = new Dictionary<int, string>();
        foreach (var cell in sheet.Row(headerRow).CellsUsed())
        {
            var key = Key(cell.GetString());
            if (key.Length > 0) columns.TryAdd(cell.Address.ColumnNumber, key);
        }

        var rows = new List<ExcelRow>();
        for (var r = headerRow + 1; r <= used.LastRow().RowNumber(); r++)
        {
            var cells = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var (column, key) in columns)
                cells[key] = Text(sheet.Cell(r, column));
            if (cells.Values.Any(v => v is not null))
                rows.Add(new ExcelRow(r, cells));
        }
        return rows;
    }

    /// <summary>"ExpiryDate (تاريخ الانتهاء)" → "ExpiryDate".</summary>
    public static string Key(string header)
    {
        var text = header.Trim();
        var end = text.IndexOfAny([' ', '(', '\t']);
        return end < 0 ? text : text[..end];
    }

    private static string? Text(IXLCell cell)
    {
        if (cell.IsEmpty()) return null;
        var value = cell.Value;
        var text = value.Type switch
        {
            XLDataType.DateTime => value.GetDateTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            XLDataType.Number => value.GetNumber().ToString(CultureInfo.InvariantCulture),
            XLDataType.Boolean => value.GetBoolean() ? "true" : "false",
            _ => cell.GetFormattedString(),
        };
        text = text.Trim();
        return text.Length == 0 ? null : text;
    }
}
