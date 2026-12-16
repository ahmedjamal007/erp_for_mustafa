using System.Globalization;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Contracts.Treasury;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace MedicalTrading.Reporting.Pdf;

/// <summary>Renders a sales invoice (plan 10 §7) as an A4 PDF, or as page images for the on-screen preview.</summary>
public interface IInvoicePdf
{
    byte[] Pdf(InvoicePrintDto model);

    /// <summary>One PNG per page (for the preview and for printing through Windows).</summary>
    IReadOnlyList<byte[]> Pages(InvoicePrintDto model, int dpi = 150);
}

/// <summary>
/// Arabic, right to left. A plain, temporary layout until the client's design arrives (plan 10 §7).
/// QuestPDF Community licence (free under USD 1M yearly revenue, plan 10 P14).
/// </summary>
public sealed class InvoicePdf : IInvoicePdf
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const string Font = "Tahoma";
    private static readonly string[] LineTitles = ["#", "الصنف", "التشغيلة / الصلاحية", "الكمية", "بونص", "السعر", "الإجمالي"];
    private static readonly string[] PaymentTitles = ["الطريقة", "المبلغ", "بالجنيه", "التفاصيل"];
    private const string Line = "#9E9E9E";
    private const string Shade = "#EEF3F8";

    static InvoicePdf()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        // Tahoma (with Arabic) ships with every Windows. It is registered from the Windows fonts folder, not shipped with the app,
        // so every PC prints the same; only if it is missing are the other installed fonts allowed.
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        var registered = 0;
        foreach (var file in (string[])["tahoma.ttf", "tahomabd.ttf"])
        {
            var path = Path.Combine(folder, file);
            if (!File.Exists(path)) continue;
            FontManager.RegisterFontFromStream(new MemoryStream(File.ReadAllBytes(path)));
            registered++;
        }
        if (registered == 0) QuestPDF.Settings.UseSystemFonts = true;
    }

    public byte[] Pdf(InvoicePrintDto model) => Build(model).GeneratePdf();

    public IReadOnlyList<byte[]> Pages(InvoicePrintDto model, int dpi = 150) =>
        [.. Build(model).GenerateImages(new ImageGenerationSettings { ImageFormat = ImageFormat.Png, RasterDpi = dpi })];

    private static Document Build(InvoicePrintDto model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var i = model.Invoice;
        return Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(1.2f, Unit.Centimetre);
            page.ContentFromRightToLeft();
            page.DefaultTextStyle(t => t.FontFamily(Font).FontSize(9.5f));

            page.Header().Element(c => Header(c, model));
            page.Content().PaddingVertical(8).Column(col =>
            {
                col.Spacing(8);
                col.Item().Element(c => Parties(c, i));
                col.Item().Element(c => Lines(c, i));
                col.Item().Element(c => Totals(c, i));
                if (i.Payments.Count > 0) col.Item().Element(c => Payments(c, i));
                if (!string.IsNullOrWhiteSpace(i.Notes)) col.Item().Text(t => { t.Span("ملاحظات: ").SemiBold(); t.Span(i.Notes); });
                col.Item().PaddingTop(30).Row(r =>
                {
                    r.RelativeItem().AlignCenter().Text("توقيع المستلم: ....................................");
                    r.RelativeItem().AlignCenter().Text("توقيع البائع: ....................................");
                });
            });
            page.Footer().AlignCenter().Text(t =>
            {
                t.DefaultTextStyle(s => s.FontSize(8).FontColor(Colors.Grey.Darken1));
                t.Span("صفحة ");
                t.CurrentPageNumber();
                t.Span(" من ");
                t.TotalPages();
            });
        }));
    }

    private static void Header(IContainer container, InvoicePrintDto model)
    {
        var h = model.Header;
        var i = model.Invoice;
        container.Column(col =>
        {
            col.Item().Row(row =>
            {
                row.RelativeItem().Column(c =>
                {
                    c.Item().Text(h.CompanyName).FontSize(16).Bold();
                    if (!string.IsNullOrWhiteSpace(h.AdditionalInfo)) c.Item().Text(h.AdditionalInfo).FontSize(8.5f);
                    foreach (var location in h.Locations) c.Item().Text(location).FontSize(8.5f);
                    if (h.Phones.Count > 0) c.Item().Text(string.Join("  |  ", h.Phones.Select(Ltr))).FontSize(8.5f);
                });
                if (h.Logo is { Length: > 0 } logo)
                    row.ConstantItem(90).Height(70).AlignMiddle().AlignCenter().Image(logo).FitArea();
            });
            col.Item().PaddingTop(6).LineHorizontal(1).LineColor(Line);
            col.Item().PaddingTop(6).Row(row =>
            {
                row.RelativeItem().Text("فاتورة مبيعات").FontSize(14).Bold();
                if (model.IsCopy)
                    row.ConstantItem(70).Border(1.5f).BorderColor(Colors.Red.Medium).AlignCenter().AlignMiddle()
                        .Text("نسخة").FontSize(14).Bold().FontColor(Colors.Red.Medium);
            });
            col.Item().PaddingTop(4).Row(row =>
            {
                row.RelativeItem().Text(t => { t.Span("رقم الفاتورة: ").SemiBold(); t.Span(Ltr(i.InvoiceNo)); });
                row.RelativeItem().Text(t =>
                {
                    t.Span("التاريخ: ").SemiBold();
                    t.Span(Ltr(i.ConfirmedAtUtc.ToLocalTime().ToString("yyyy-MM-dd  HH:mm", Inv)));
                });
                row.RelativeItem().Text(t => { t.Span("البائع: ").SemiBold(); t.Span(i.CashierName ?? ""); });
            });
        });
    }

    private static void Parties(IContainer container, SalesInvoiceDto i) =>
        container.Background(Shade).Padding(6).Row(row =>
        {
            row.RelativeItem(2).Text(t => { t.Span("العميل: ").SemiBold(); t.Span(i.CustomerName); });
            row.RelativeItem().Text(t => { t.Span("الكود: ").SemiBold(); t.Span(Ltr(i.CustomerCode)); });
            row.RelativeItem().Text(t => { t.Span("الهاتف: ").SemiBold(); t.Span(Ltr(i.CustomerMobile ?? "-")); });
        });

    private static void Lines(IContainer container, SalesInvoiceDto i) =>
        container.Table(table =>
        {
            table.ColumnsDefinition(c =>
            {
                c.ConstantColumn(22);
                c.RelativeColumn(4);
                c.RelativeColumn(2.2f);
                c.RelativeColumn(1.1f);
                c.RelativeColumn(1.1f);
                c.RelativeColumn(1.6f);
                c.RelativeColumn(1.9f);
            });
            table.Header(h =>
            {
                foreach (var title in LineTitles)
                    h.Cell().Background(Shade).Border(0.5f).BorderColor(Line).Padding(3).AlignCenter().Text(title).SemiBold();
            });
            foreach (var l in i.Lines)
            {
                Cell(table).AlignCenter().Text(l.LineNo.ToString(Inv));
                Cell(table).Text(t =>
                {
                    t.Line(l.ProductNameAr);
                    t.Span(l.ProductCode).FontSize(7.5f).FontColor(Colors.Grey.Darken1);
                });
                Cell(table).AlignCenter().Text(t =>
                {
                    t.Line(l.BatchNo).FontSize(8.5f);
                    if (l.ExpiryDate is { } e) t.Span(e.ToString("yyyy-MM", Inv)).FontSize(8.5f);
                });
                Cell(table).AlignCenter().Text(l.Quantity.ToString("N0", Inv));
                Cell(table).AlignCenter().Text(l.BonusQuantity == 0 ? "-" : l.BonusQuantity.ToString("N0", Inv));
                Cell(table).AlignLeft().Text(Money(l.UnitPriceSdg));
                Cell(table).AlignLeft().Text(Money(l.LineTotalSdg));
            }
        });

    private static IContainer Cell(TableDescriptor table) => table.Cell().Border(0.5f).BorderColor(Line).Padding(3).AlignMiddle();

    private static void Totals(IContainer container, SalesInvoiceDto i) =>
        container.Row(row =>
        {
            row.RelativeItem(3).PaddingLeft(10).Column(c =>
            {
                c.Item().Text(t => { t.Span("المبلغ كتابةً: ").SemiBold(); t.Span(i.AmountInWords); });
                c.Item().PaddingTop(4).Text(t =>
                {
                    t.Span("سعر الصرف: ").SemiBold();
                    t.Span(i.ExchangeRate.ToString("N2", Inv) + " جنيه للدولار");
                });
                c.Item().PaddingTop(4).Text(t => { t.Span("رصيد العميل السابق: ").SemiBold(); t.Span(Money(i.CustomerBalanceBeforeSdg)); });
                c.Item().Text(t => { t.Span("رصيد العميل الحالي: ").SemiBold(); t.Span(Money(i.CustomerBalanceAfterSdg)); });
            });
            row.RelativeItem(2).Border(0.5f).BorderColor(Line).Padding(4).Column(c =>
            {
                Total(c, "المجموع", Money(i.SubtotalSdg));
                if (i.DiscountSdg > 0)
                    Total(c, i.DiscountType == DiscountTypeDto.Percent ? $"الخصم ({i.DiscountValue.ToString("0.##", Inv)}%)" : "الخصم",
                        "- " + Money(i.DiscountSdg));
                Total(c, "الصافي (جنيه)", Money(i.NetSdg), bold: true);
                Total(c, "الصافي (دولار)", "$ " + i.NetUsd.ToString("N2", Inv));
                Total(c, "المدفوع", Money(i.PaidSdg));
                if (i.ChangeSdg > 0) Total(c, "الباقي للعميل (فكة)", Money(i.ChangeSdg));
                Total(c, "المتبقي على العميل", Money(i.RemainingSdg), bold: i.RemainingSdg > 0);
            });
        });

    private static void Total(ColumnDescriptor c, string label, string value, bool bold = false) =>
        c.Item().PaddingVertical(1).Row(r =>
        {
            var l = r.RelativeItem().Text(label);
            var v = r.RelativeItem().AlignLeft().Text(value);
            if (bold) { l.Bold(); v.Bold(); }
        });

    private static void Payments(IContainer container, SalesInvoiceDto i) =>
        container.Column(col =>
        {
            col.Item().Text("المدفوعات").SemiBold();
            col.Item().Table(table =>
            {
                table.ColumnsDefinition(c =>
                {
                    c.RelativeColumn(1.4f);
                    c.RelativeColumn(1.6f);
                    c.RelativeColumn(1.6f);
                    c.RelativeColumn(5);
                });
                foreach (var title in PaymentTitles)
                    table.Cell().Background(Shade).Border(0.5f).BorderColor(Line).Padding(3).AlignCenter().Text(title).SemiBold();
                foreach (var p in i.Payments)
                {
                    Cell(table).AlignCenter().Text(p.Method switch
                    {
                        PaymentMethodDto.Cash => "نقداً",
                        PaymentMethodDto.BankTransfer => "تحويل بنكي",
                        _ => "شيك",
                    });
                    Cell(table).AlignLeft().Text(p.Currency == CurrencyDto.Usd ? "$ " + p.Amount.ToString("N2", Inv) : Money(p.Amount));
                    Cell(table).AlignLeft().Text(Money(p.AmountSdg));
                    Cell(table).Text(Details(p)).FontSize(8.5f);
                }
            });
        });

    private static string Details(InvoicePaymentDto p)
    {
        var parts = new List<string>();
        if (p.Method == PaymentMethodDto.Cheque)
        {
            if (p.BankName is not null) parts.Add("بنك: " + p.BankName);
            if (p.ChequeNo is not null) parts.Add("شيك رقم: " + Ltr(p.ChequeNo));
            if (p.ChequeDate is { } d) parts.Add("تاريخ الشيك: " + Ltr(d.ToString("yyyy-MM-dd", Inv)));
        }
        if (p.BankAccount is not null) parts.Add((p.Method == PaymentMethodDto.Cheque ? "حساب الإيداع: " : "إلى حساب: ") + Ltr(p.BankAccount));
        if (p.TransactionNo is not null) parts.Add("رقم العملية: " + Ltr(p.TransactionNo));
        if (!string.IsNullOrWhiteSpace(p.Notes)) parts.Add(p.Notes);
        return string.Join(" - ", parts);
    }

    private static string Money(decimal value) => value.ToString("N2", Inv) + " ج.س";

    /// <summary>Keeps numbers with separators (dates, phones, references) in reading order inside right-to-left text.</summary>
    private static string Ltr(string value) => "\u2066" + value + "\u2069";
}
