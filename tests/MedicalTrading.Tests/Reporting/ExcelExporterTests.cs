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
