using System.Globalization;
using MedicalTrading.Contracts.Sales;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace MedicalTrading.Reporting.Pdf;

/// <summary>The return voucher «إشعار مرتجع مبيعات» (plan 14, Q7): A4, Arabic, right to left, like the invoice.</summary>
public interface IReturnPdf
{
    byte[] Pdf(ReturnPrintDto model);

    /// <summary>One PNG per page (for the preview and for printing through Windows).</summary>
    IReadOnlyList<byte[]> Pages(ReturnPrintDto model, int dpi = 150);
}

public sealed class ReturnPdf : IReturnPdf
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private const string Font = "Tahoma";
    private static readonly string[] LineTitles = ["#", "الصنف", "التشغيلة / الصلاحية", "الكمية", "بونص", "السعر", "القيمة"];
    private const string Line = "#9E9E9E";
    private const string Shade = "#EEF3F8";

    static ReturnPdf() => PdfSetup.Ensure();

    public byte[] Pdf(ReturnPrintDto model) => Build(model).GeneratePdf();

    public IReadOnlyList<byte[]> Pages(ReturnPrintDto model, int dpi = 150) =>
        [.. Build(model).GenerateImages(new ImageGenerationSettings { ImageFormat = ImageFormat.Png, RasterDpi = dpi })];

    private static Document Build(ReturnPrintDto model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var r = model.Return;
        var h = model.Header;
        return Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(1.2f, Unit.Centimetre);
            page.ContentFromRightToLeft();
            page.DefaultTextStyle(t => t.FontFamily(Font).FontSize(9.5f));

            page.Header().Column(col =>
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
                    if (h.Logo is { Length: > 0 } logo) row.ConstantItem(90).Height(70).AlignMiddle().AlignCenter().Image(logo).FitArea();
                });
                col.Item().PaddingTop(6).LineHorizontal(1).LineColor(Line);
                col.Item().PaddingTop(6).Row(row =>
                {
                    row.RelativeItem().Text("إشعار مرتجع مبيعات").FontSize(14).Bold();
                    if (model.IsCopy)
                        row.ConstantItem(70).Border(1.5f).BorderColor(Colors.Red.Medium).AlignCenter().AlignMiddle()
                            .Text("نسخة").FontSize(14).Bold().FontColor(Colors.Red.Medium);
                });
                col.Item().PaddingTop(4).Row(row =>
                {
                    row.RelativeItem().Text(t => { t.Span("رقم المرتجع: ").SemiBold(); t.Span(Ltr(r.ReturnNo)); });
                    row.RelativeItem().Text(t => { t.Span("التاريخ: ").SemiBold(); t.Span(Ltr(r.ReturnedAtUtc.ToLocalTime().ToString("yyyy-MM-dd  HH:mm", Inv))); });
                    row.RelativeItem().Text(t => { t.Span("المستخدم: ").SemiBold(); t.Span(r.UserName ?? ""); });
                });
            });

            page.Content().PaddingVertical(8).Column(col =>
            {
                col.Spacing(8);
                col.Item().Background(Shade).Padding(6).Row(row =>
                {
                    row.RelativeItem(2).Text(t => { t.Span("العميل: ").SemiBold(); t.Span(r.CustomerName); });
                    row.RelativeItem().Text(t => { t.Span("الكود: ").SemiBold(); t.Span(Ltr(r.CustomerCode)); });
                    row.RelativeItem(2).Text(t =>
                    {
                        t.Span("الفاتورة: ").SemiBold();
                        t.Span(Ltr(r.InvoiceNo) + "  (" + Ltr(r.InvoiceDateUtc.ToLocalTime().ToString("yyyy-MM-dd", Inv)) + ")");
                    });
                });
                col.Item().Table(table =>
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
                    table.Header(hd =>
                    {
                        foreach (var title in LineTitles)
                            hd.Cell().Background(Shade).Border(0.5f).BorderColor(Line).Padding(3).AlignCenter().Text(title).SemiBold();
                    });
                    foreach (var l in r.Lines)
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
                        Cell(table).AlignLeft().Text(Money(l.ValueSdg));
                    }
                });
                col.Item().Row(row =>
                {
                    row.RelativeItem(3).PaddingLeft(10).Column(c =>
                    {
                        c.Item().Text(t => { t.Span("سعر صرف الفاتورة: ").SemiBold(); t.Span(r.ExchangeRate.ToString("N2", Inv) + " جنيه للدولار"); });
                        if (!string.IsNullOrWhiteSpace(r.Reason)) c.Item().PaddingTop(4).Text(t => { t.Span("سبب الإرجاع: ").SemiBold(); t.Span(r.Reason); });
                    });
                    row.RelativeItem(2).Border(0.5f).BorderColor(Line).Padding(4).Column(c =>
                    {
                        Total(c, "قيمة المرتجع (جنيه)", Money(r.ValueSdg), bold: true);
                        Total(c, "قيمة المرتجع (دولار)", "$ " + r.ValueUsd.ToString("N2", Inv));
                        Total(c, "خُصم من المديونية", Money(r.DebtReducedSdg));
                        Total(c, "رُدّ للعميل نقداً", Money(r.RefundSdg), bold: r.RefundSdg > 0);
                    });
                });
                col.Item().PaddingTop(30).Row(row =>
                {
                    row.RelativeItem().AlignCenter().Text("توقيع العميل: ....................................");
                    row.RelativeItem().AlignCenter().Text("توقيع الموظف: ....................................");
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

    private static IContainer Cell(TableDescriptor table) => table.Cell().Border(0.5f).BorderColor(Line).Padding(3).AlignMiddle();

    private static void Total(ColumnDescriptor c, string label, string value, bool bold = false) =>
        c.Item().PaddingVertical(1).Row(r =>
        {
            var l = r.RelativeItem().Text(label);
            var v = r.RelativeItem().AlignLeft().Text(value);
            if (bold) { l.Bold(); v.Bold(); }
        });

    private static string Money(decimal value) => value.ToString("N2", Inv) + " ج.س";

    private static string Ltr(string value) => "\u2066" + value + "\u2069";
}
