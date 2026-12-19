using MedicalTrading.Contracts.Sales;
using MedicalTrading.Reporting.Pdf;

namespace MedicalTrading.Tests.Reporting;

public sealed class ReturnPdfTests
{
    private static readonly PrintHeaderDto Header =
        new("توكيلي للتجارة الطبية", "سجل تجاري 12345", ["0912 000 000"], ["الخرطوم - السوق العربي"], null);

    private static ReturnPrintDto Model(bool copy) => new(new SalesReturnDto(1, "RET-2026-000001",
        new DateTime(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc), 7, "INV-2026-000007", new DateTime(2026, 12, 18, 9, 0, 0, DateTimeKind.Utc),
        "C000012", "صيدلية الشفاء", "أحمد", "علبة تالفة", 500m, 290m, 0.58m, 200m, 90m, copy ? 1 : 0,
        [
            new SalesReturnLineDto(1, "P000001", "حقنة 5 مل", "B-1", new DateOnly(2028, 1, 1), 2, 0, 100m, 193.33m),
            new SalesReturnLineDto(2, "P000002", "شاش طبي", "-", null, 1, 1, 100m, 96.67m),
        ]), Header, copy);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Renders_a_return_voucher_as_pdf_and_a_page_image(bool copy)
    {
        var pdf = new ReturnPdf();

        var bytes = pdf.Pdf(Model(copy));
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        var png = Assert.Single(pdf.Pages(Model(copy), 72));
        Assert.Equal(0x89, png[0]);
        var dump = Environment.GetEnvironmentVariable("MT_RETURN_PNG");
        if (!string.IsNullOrEmpty(dump)) File.WriteAllBytes(dump, pdf.Pages(Model(copy), 110)[0]);
    }
}
