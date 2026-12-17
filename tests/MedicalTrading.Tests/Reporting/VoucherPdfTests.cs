using MedicalTrading.Contracts.Sales;
using MedicalTrading.Contracts.Suppliers;
using MedicalTrading.Contracts.Treasury;
using MedicalTrading.Reporting.Pdf;

namespace MedicalTrading.Tests.Reporting;

public sealed class VoucherPdfTests
{
    private static readonly PrintHeaderDto Header =
        new("توكيلي للتجارة الطبية", "سجل تجاري 12345", ["0912 000 000"], ["الخرطوم - السوق العربي"], null);

    private static VoucherPrintDto Voucher(VoucherKindDto kind, bool copy) => new(kind, "SPAY-2026-000001",
        new DateTime(2026, 12, 16, 9, 0, 0, DateTimeKind.Utc), "S000001", "شركة النيل للأدوية", 1_450_000m, 3222.22m, 450m,
        ArabicAmountInWords.Sdg(1_450_000m),
        [
            new VoucherLineDto(PaymentMethodDto.Cash, CurrencyDto.Sdg, 450_000m, null),
            new VoucherLineDto(PaymentMethodDto.Cheque, CurrencyDto.Sdg, 1_000_000m, "بنك الخرطوم - 001  ·  شيك 778899  ·  2027-01-15"),
        ],
        2_000_000m, 550_000m, "أحمد", "دفعة من الحساب", ["PUR-2026-000001", "PUR-2026-000002"], Header, copy);

    [Theory]
    [InlineData(VoucherKindDto.SupplierPayment, false)]
    [InlineData(VoucherKindDto.CustomerReceipt, true)]
    public void Renders_an_a5_voucher_as_pdf_and_a_page_image(VoucherKindDto kind, bool copy)
    {
        var pdf = new VoucherPdf();

        var bytes = pdf.Pdf(Voucher(kind, copy));
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));

        var png = Assert.Single(pdf.Pages(Voucher(kind, copy), 72));
        Assert.Equal(0x89, png[0]);
        var dump = Environment.GetEnvironmentVariable("MT_VOUCHER_PNG");
        if (!string.IsNullOrEmpty(dump)) File.WriteAllBytes(dump.Replace("{kind}", kind.ToString(), StringComparison.Ordinal), pdf.Pages(Voucher(kind, copy), 110)[0]);
    }

    [Fact]
    public void Renders_a_supplier_statement_with_invoice_details()
    {
        var invoice = new PurchaseInvoiceDto(1, "PUR-2026-000001", 1, "S000001", "شركة النيل للأدوية", "N-552", new DateOnly(2026, 12, 1),
            new DateOnly(2026, 12, 31), CurrencyDto.Usd, 450m, 1000m, DiscountTypeDto.None, 0, 0, 1000m, 450_000m, 0, 1000m,
            PurchaseInvoiceStatusDto.Posted, null, DateTime.UtcNow, "أحمد", true, null,
            [new PurchaseInvoiceLineDto(1, 1, "P000001", "حقنة 5 مل", 1, "B-1", new DateOnly(2028, 1, 1), 100, 10, 10m, 1000m, 4090.91m, null, 6000m, true)],
            [], [], 1);
        var statement = new SupplierStatementDto(1, "S000001", "شركة النيل للأدوية", null, null, null, 0, 0, 450_000m, 450_000m, 450m, 1000m,
            [new SupplierStatementLineDto(new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc), SupplierEntryTypeDto.Invoice, 1, "PUR-2026-000001",
                "Invoice N-552", 0, 450_000m, 450_000m, 1000m, 450m)],
            450_000m, 0, [invoice], Header);

        var bytes = new SupplierStatementPdf().Pdf(statement);

        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
    }
}
