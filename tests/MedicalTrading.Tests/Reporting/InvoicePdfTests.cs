using MedicalTrading.Contracts.Sales;
using MedicalTrading.Contracts.Treasury;
using MedicalTrading.Reporting.Pdf;

namespace MedicalTrading.Tests.Reporting;

public sealed class InvoicePdfTests
{
    internal static InvoicePrintDto Sample(bool copy)
    {
        var invoice = new SalesInvoiceDto(1, "INV-2026-000001", new DateTime(2026, 12, 16, 8, 30, 0, DateTimeKind.Utc), 5, "C000005",
            "صيدلية الشفاء", "0912345678", "أحمد", 500m, 1500m, DiscountTypeDto.Percent, 10m, 150m, 1350m, 2.7m, 1000m, 2m, 350m, 0.7m, 0m,
            ArabicAmountInWords.Sdg(1350m), "يُسلَّم صباحاً", 200m, 550m, 0,
            [
                new InvoiceLineDto(1, 1, "P000001", "حقنة 5 مل", "Syringe 5ml", "B-2027", new DateOnly(2027, 6, 1), 10, 2, 100m, 1000m),
                new InvoiceLineDto(2, 2, "P000002", "قفازات طبية مقاس متوسط", null, "", null, 5, 0, 100m, 500m),
            ],
            [
                new InvoicePaymentDto(1, PaymentMethodDto.Cash, CurrencyDto.Sdg, 500m, 500m, 500m, 1m, null, null, null, null, null, null, null),
                new InvoicePaymentDto(2, PaymentMethodDto.Cheque, CurrencyDto.Sdg, 500m, 500m, 500m, 1m, "Bank of Khartoum - 001 (SDG)", "بنك الخرطوم",
                    "123456", "TRX-9", new DateOnly(2027, 1, 15), ChequeStatusDto.Pending, null),
            ]);
        var header = new PrintHeaderDto("توكيلي للتجارة الطبية", "سجل تجاري 12345", ["0912 000 000", "0123 456 789"], ["الخرطوم - السوق العربي"], null);
        return new InvoicePrintDto(invoice, header, copy);
    }

    [Fact]
    public void Renders_an_arabic_a4_invoice_as_pdf_and_page_images()
    {
        var pdf = new InvoicePdf();

        var bytes = pdf.Pdf(Sample(copy: false));
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));

        var pages = pdf.Pages(Sample(copy: true), 72);
        var png = Assert.Single(pages);
        Assert.Equal(0x89, png[0]); // PNG signature
        var dump = Environment.GetEnvironmentVariable("MT_INVOICE_PNG");
        if (!string.IsNullOrEmpty(dump)) File.WriteAllBytes(dump, pdf.Pages(Sample(copy: true), 110)[0]);
    }
}
