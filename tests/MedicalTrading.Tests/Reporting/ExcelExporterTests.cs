using ClosedXML.Excel;
using MedicalTrading.Reporting.Excel;

namespace MedicalTrading.Tests.Reporting;

public sealed class ExcelExporterTests
{
    private sealed record Row(string Name, decimal Price, int Qty, DateTime Date);

    [Fact]
    public void Export_keeps_numbers_numeric_and_adds_title_and_filter()
    {
        var rows = new[]
        {
            new Row("قفازات طبية", 1500.50m, 10, new DateTime(2026, 12, 1)),
            new Row("Syringe 5ml", 200m, 300, new DateTime(2026, 12, 2)),
        };
        ExcelColumn<Row>[] columns =
        [
            new("Product", r => r.Name),
            new("Price", r => r.Price, ExcelColumn<Row>.Money),
            new("Qty", r => r.Qty),
            new("Date", r => r.Date, ExcelColumn<Row>.Date),
        ];

        var bytes = new ExcelExporter().Export("Stock", columns, rows, new ExcelExportOptions { Title = "Stock list", RightToLeft = true });

        using var workbook = new XLWorkbook(new MemoryStream(bytes));
        var sheet = workbook.Worksheet("Stock");
        Assert.True(sheet.RightToLeft);
        Assert.Equal("Stock list", sheet.Cell(1, 1).GetString());
        Assert.Equal("Product", sheet.Cell(3, 1).GetString());     // header after title + blank line
        Assert.Equal("قفازات طبية", sheet.Cell(4, 1).GetString());
        Assert.True(sheet.Cell(4, 2).Value.IsNumber);
        Assert.Equal(1500.50, sheet.Cell(4, 2).GetDouble(), 2);
        Assert.True(sheet.Cell(5, 4).Value.IsDateTime);
        Assert.NotNull(sheet.AutoFilter);
    }
}

public sealed class ExcelReaderTests
{
    [Fact]
    public void Reads_rows_by_header_key_with_dates_and_numbers_as_text()
    {
        using var workbook = new ClosedXML.Excel.XLWorkbook();
        var sheet = workbook.Worksheets.Add("Stock");
        sheet.Cell(1, 1).Value = "Code (الكود)";
        sheet.Cell(1, 2).Value = "ExpiryDate (تاريخ الانتهاء)";
        sheet.Cell(1, 3).Value = "Quantity";
        sheet.Cell(2, 1).Value = "P000001";
        sheet.Cell(2, 2).Value = new DateTime(2027, 6, 30);
        sheet.Cell(2, 3).Value = 1500;
        sheet.Cell(4, 1).Value = "P000002"; // row 3 is empty
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        stream.Position = 0;

        var rows = MedicalTrading.Reporting.Excel.ExcelReader.Read(stream);

        Assert.Equal([2, 4], rows.Select(r => r.RowNumber));
        Assert.Equal("P000001", rows[0]["Code"]);
        Assert.Equal("2027-06-30", rows[0]["ExpiryDate"]);
        Assert.Equal("1500", rows[0]["Quantity"]);
        Assert.Null(rows[1]["Quantity"]);
    }
}
