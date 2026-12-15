using ClosedXML.Excel;

namespace MedicalTrading.Reporting.Excel;

public interface IExcelExporter
{
    byte[] Export<T>(string sheetName, IReadOnlyList<ExcelColumn<T>> columns, IEnumerable<T> rows, ExcelExportOptions? options = null);
}

/// <summary>
/// Produces a real .xlsx (not CSV): numbers stay numbers and dates stay dates so staff can keep
/// working with formulas, filters and pivots in Excel. Header row is frozen and filterable.
/// </summary>
public sealed class ExcelExporter : IExcelExporter
{
    public byte[] Export<T>(string sheetName, IReadOnlyList<ExcelColumn<T>> columns, IEnumerable<T> rows, ExcelExportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(rows);
        options ??= new ExcelExportOptions();

        using var workbook = new XLWorkbook();
        var sheet = workbook.Worksheets.Add(SafeSheetName(sheetName));
        sheet.RightToLeft = options.RightToLeft;

        var row = 1;
        if (!string.IsNullOrWhiteSpace(options.Title))
        {
            sheet.Cell(row, 1).Value = options.Title;
            sheet.Cell(row, 1).Style.Font.SetBold().Font.SetFontSize(14);
            row++;
        }
        if (!string.IsNullOrWhiteSpace(options.Subtitle))
        {
            sheet.Cell(row, 1).Value = options.Subtitle;
            sheet.Cell(row, 1).Style.Font.SetItalic();
            row++;
        }
        if (row > 1) row++; // blank line between title block and table

        var headerRow = row;
        for (var c = 0; c < columns.Count; c++)
            sheet.Cell(headerRow, c + 1).Value = columns[c].Header;

        foreach (var item in rows)
        {
            row++;
            for (var c = 0; c < columns.Count; c++)
            {
                var cell = sheet.Cell(row, c + 1);
                cell.Value = ToCellValue(columns[c].Value(item));
                if (columns[c].NumberFormat is { } format)
                    cell.Style.NumberFormat.Format = format;
            }
        }

        var table = sheet.Range(headerRow, 1, Math.Max(row, headerRow), columns.Count);
        var header = sheet.Range(headerRow, 1, headerRow, columns.Count);
        header.Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#DDEBF7"));
        table.Style.Border.SetOutsideBorder(XLBorderStyleValues.Thin).Border.SetInsideBorder(XLBorderStyleValues.Thin);
        table.SetAutoFilter();
        sheet.SheetView.FreezeRows(headerRow);
        sheet.Columns(1, columns.Count).AdjustToContents(headerRow, row, 8, 60);

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static XLCellValue ToCellValue(object? value) => value switch
    {
        null => Blank.Value,
        string s => s,
        bool b => b,
        DateTime d => d,
        DateOnly d => d.ToDateTime(TimeOnly.MinValue),
        DateTimeOffset d => d.LocalDateTime,
        TimeSpan t => t,
        decimal m => m,
        double d => d,
        float f => f,
        int i => i,
        long l => l,
        short s => s,
        byte b => b,
        Enum e => e.ToString(),
        _ => value.ToString(),
    };

    private static string SafeSheetName(string name)
    {
        var invalid = new[] { ':', '\\', '/', '?', '*', '[', ']' };
        var cleaned = new string([.. name.Select(ch => invalid.Contains(ch) ? '_' : ch)]).Trim();
        if (cleaned.Length == 0) cleaned = "Sheet1";
        return cleaned.Length > 31 ? cleaned[..31] : cleaned;
    }
}
