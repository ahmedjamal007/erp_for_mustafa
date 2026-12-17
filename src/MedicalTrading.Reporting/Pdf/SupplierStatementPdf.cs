using System.Globalization;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Contracts.Suppliers;
using MedicalTrading.Contracts.Treasury;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace MedicalTrading.Reporting.Pdf;

/// <summary>كشف حساب مورد (plan 11 §5, A11): the movements of a period with the invoices' lines.</summary>
public interface ISupplierStatementPdf
{
    byte[] Pdf(SupplierStatementDto model);
}

public sealed class SupplierStatementPdf : ISupplierStatementPdf
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly string[] Titles = ["التاريخ", "البيان", "المستند", "مدين (سداد)", "دائن (فاتورة)", "الرصيد"];
    private static readonly string[] LineTitles = ["الصنف", "التشغيلة / الصلاحية", "الكمية", "بونص", "السعر", "الإجمالي"];
    private const string Line = "#9E9E9E";
    private const string Shade = "#EEF3F8";

    static SupplierStatementPdf() => PdfSetup.Ensure();

    public byte[] Pdf(SupplierStatementDto model) => Build(model).GeneratePdf();

    private static Document Build(SupplierStatementDto s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var header = s.Header ?? new PrintHeaderDto("", null, [], [], null);
        return Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(1.2f, Unit.Centimetre);
            page.ContentFromRightToLeft();
            page.DefaultTextStyle(t => t.FontFamily(PdfSetup.Font).FontSize(9));

            page.Header().Column(col =>
            {
                col.Item().Row(row =>
                {
                    row.RelativeItem().Column(c =>
                    {
                        c.Item().Text(header.CompanyName).FontSize(15).Bold();
                        if (header.Phones.Count > 0) c.Item().Text(string.Join("  |  ", header.Phones.Select(Ltr))).FontSize(8);
                    });
                    if (header.Logo is { Length: > 0 } logo) row.ConstantItem(80).Height(60).AlignMiddle().AlignCenter().Image(logo).FitArea();
                });
                col.Item().PaddingTop(4).LineHorizontal(1).LineColor(Line);
                col.Item().PaddingTop(4).Text("كشف حساب مورد").FontSize(14).Bold();
                col.Item().Row(row =>
                {
                    row.RelativeItem(2).Text(t => { t.Span("المورد: ").SemiBold(); t.Span(s.Name + "  (" + s.Code + ")"); });
                    row.RelativeItem(2).Text(t =>
                    {
                        t.Span("الفترة: ").SemiBold();
                        t.Span(Ltr((s.From?.ToString("yyyy-MM-dd", Inv) ?? "البداية") + "  →  " + (s.To?.ToString("yyyy-MM-dd", Inv) ?? "اليوم")));
                    });
                    row.RelativeItem().Text(t => { t.Span("طُبع: ").SemiBold(); t.Span(Ltr(DateTime.Now.ToString("yyyy-MM-dd HH:mm", Inv))); });
                });
            });

            page.Content().PaddingVertical(6).Column(col =>
            {
                col.Spacing(6);
                col.Item().Table(table =>
                {
                    table.ColumnsDefinition(c =>
                    {
                        c.RelativeColumn(1.5f);
                        c.RelativeColumn(4);
                        c.RelativeColumn(1.8f);
                        c.RelativeColumn(1.5f);
                        c.RelativeColumn(1.5f);
                        c.RelativeColumn(1.6f);
                    });
                    table.Header(h =>
                    {
                        foreach (var title in Titles)
                            h.Cell().Background(Shade).Border(0.5f).BorderColor(Line).Padding(3).AlignCenter().Text(title).SemiBold();
                    });
                    Cell(table).Text("");
                    Cell(table).Text("الرصيد الافتتاحي").SemiBold();
                    Cell(table).Text("");
                    Cell(table).Text("");
                    Cell(table).Text("");
                    Cell(table).AlignLeft().Text(Number(s.OpeningBalanceSdg)).SemiBold();
                    foreach (var l in s.Lines)
                    {
                        Cell(table).Text(Ltr(l.EntryDateUtc.ToLocalTime().ToString("yyyy-MM-dd", Inv)));
                        Cell(table).Text(l.Description ?? "").FontSize(8);
                        Cell(table).Text(Ltr(l.DocumentNumber)).FontSize(8);
                        Cell(table).AlignLeft().Text(l.DebitSdg == 0 ? "" : Number(l.DebitSdg));
                        Cell(table).AlignLeft().Text(l.CreditSdg == 0 ? "" : Number(l.CreditSdg));
                        Cell(table).AlignLeft().Text(Number(l.BalanceSdg));
                    }
                });
                col.Item().Border(0.5f).BorderColor(Line).Padding(5).Column(c =>
                {
                    c.Item().Row(r =>
                    {
                        r.RelativeItem().Text(t => { t.Span("مجموع الفواتير: ").SemiBold(); t.Span(Money(s.TotalCreditSdg)); });
                        r.RelativeItem().Text(t => { t.Span("مجموع السداد: ").SemiBold(); t.Span(Money(s.TotalDebitSdg)); });
                    });
                    c.Item().Text(t =>
                    {
                        t.Span("الرصيد المستحق للمورد: ").SemiBold();
                        t.Span(Money(s.ClosingBalanceSdg)).Bold();
                        if (s.ClosingBalanceUsd is { } usd) t.Span("   ($ " + usd.ToString("N2", Inv) + ")");
                    });
                    if (s.PendingChequesSdg > 0)
                        c.Item().Text(t => { t.Span("شيكات صادرة لم تُصرف بعد: ").SemiBold(); t.Span(Money(s.PendingChequesSdg)); });
                });

                if (s.Invoices.Count > 0)
                {
                    col.Item().PaddingTop(6).Text("تفاصيل الفواتير").FontSize(11).Bold();
                    foreach (var i in s.Invoices) col.Item().Element(c => Invoice(c, i));
                }
            });
            page.Footer().AlignCenter().Text(t =>
            {
                t.DefaultTextStyle(x => x.FontSize(7.5f).FontColor(Colors.Grey.Darken1));
                t.Span("صفحة ");
                t.CurrentPageNumber();
                t.Span(" من ");
                t.TotalPages();
            });
        }));
    }

    private static void Invoice(IContainer container, PurchaseInvoiceDto i) =>
        container.ShowEntire().Column(col =>
        {
            col.Item().Background(Shade).Padding(3).Text(t =>
            {
                t.Span(Ltr(i.InvoiceNo)).SemiBold();
                t.Span("  ·  فاتورة المورد " + Ltr(i.SupplierInvoiceNo));
                t.Span("  ·  " + Ltr(i.InvoiceDate.ToString("yyyy-MM-dd", Inv)));
                t.Span("  ·  الإجمالي " + (i.Currency == CurrencyDto.Usd ? "$ " + i.Total.ToString("N2", Inv) : Money(i.Total)));
                if (i.Status == PurchaseInvoiceStatusDto.Cancelled) t.Span("  ·  ملغاة").FontColor(Colors.Red.Medium);
            });
            col.Item().Table(table =>
            {
                table.ColumnsDefinition(c =>
                {
                    c.RelativeColumn(4);
                    c.RelativeColumn(2);
                    c.RelativeColumn(1);
                    c.RelativeColumn(1);
                    c.RelativeColumn(1.4f);
                    c.RelativeColumn(1.6f);
                });
                foreach (var title in LineTitles)
                    table.Cell().Border(0.5f).BorderColor(Line).Padding(2).AlignCenter().Text(title).FontSize(8).SemiBold();
                foreach (var l in i.Lines)
                {
                    Cell(table).Text(l.ProductNameAr).FontSize(8);
                    Cell(table).AlignCenter().Text(Ltr(l.BatchNo + (l.ExpiryDate is { } e ? "  " + e.ToString("yyyy-MM", Inv) : ""))).FontSize(8);
                    Cell(table).AlignCenter().Text(l.Quantity.ToString("N0", Inv)).FontSize(8);
                    Cell(table).AlignCenter().Text(l.BonusQuantity == 0 ? "-" : l.BonusQuantity.ToString("N0", Inv)).FontSize(8);
                    Cell(table).AlignLeft().Text(l.UnitPrice.ToString("N2", Inv)).FontSize(8);
                    Cell(table).AlignLeft().Text(l.LineTotal.ToString("N2", Inv)).FontSize(8);
                }
            });
        });

    private static IContainer Cell(TableDescriptor table) => table.Cell().Border(0.5f).BorderColor(Line).Padding(2).AlignMiddle();

    private static string Number(decimal value) => value.ToString("N2", Inv);

    private static string Money(decimal value) => value.ToString("N2", Inv) + " ج.س";

    private static string Ltr(string value) => "⁦" + value + "⁩";
}
