using System.Globalization;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Contracts.Suppliers;
using MedicalTrading.Contracts.Treasury;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace MedicalTrading.Reporting.Pdf;

/// <summary>سند قبض (customer debt payment) or سند صرف (supplier payment) on A5 paper (plan 11 P15).</summary>
public interface IVoucherPdf
{
    byte[] Pdf(VoucherPrintDto model);

    /// <summary>One PNG per page (for the preview and for printing through Windows).</summary>
    IReadOnlyList<byte[]> Pages(VoucherPrintDto model, int dpi = 150);
}

public sealed class VoucherPdf : IVoucherPdf
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly string[] Titles = ["الطريقة", "المبلغ", "التفاصيل"];
    private const string Line = "#9E9E9E";
    private const string Shade = "#EEF3F8";

    static VoucherPdf() => PdfSetup.Ensure();

    public byte[] Pdf(VoucherPrintDto model) => Build(model).GeneratePdf();

    public IReadOnlyList<byte[]> Pages(VoucherPrintDto model, int dpi = 150) =>
        [.. Build(model).GenerateImages(new ImageGenerationSettings { ImageFormat = ImageFormat.Png, RasterDpi = dpi })];

    private static Document Build(VoucherPrintDto v)
    {
        ArgumentNullException.ThrowIfNull(v);
        var receipt = v.Kind == VoucherKindDto.CustomerReceipt;
        return Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.A5);
            page.Margin(1, Unit.Centimetre);
            page.ContentFromRightToLeft();
            page.DefaultTextStyle(t => t.FontFamily(PdfSetup.Font).FontSize(9));

            page.Header().Column(col =>
            {
                col.Item().Row(row =>
                {
                    row.RelativeItem().Column(c =>
                    {
                        c.Item().Text(v.Header.CompanyName).FontSize(13).Bold();
                        if (!string.IsNullOrWhiteSpace(v.Header.AdditionalInfo)) c.Item().Text(v.Header.AdditionalInfo).FontSize(7.5f);
                        foreach (var location in v.Header.Locations) c.Item().Text(location).FontSize(7.5f);
                        if (v.Header.Phones.Count > 0) c.Item().Text(string.Join("  |  ", v.Header.Phones.Select(Ltr))).FontSize(7.5f);
                    });
                    if (v.Header.Logo is { Length: > 0 } logo)
                        row.ConstantItem(70).Height(55).AlignMiddle().AlignCenter().Image(logo).FitArea();
                });
                col.Item().PaddingTop(4).LineHorizontal(1).LineColor(Line);
                col.Item().PaddingTop(4).Row(row =>
                {
                    row.RelativeItem().Text(receipt ? "سند قبض" : "سند صرف").FontSize(14).Bold();
                    if (v.IsCopy)
                        row.ConstantItem(60).Border(1.5f).BorderColor(Colors.Red.Medium).AlignCenter().AlignMiddle()
                            .Text("نسخة").FontSize(13).Bold().FontColor(Colors.Red.Medium);
                });
                col.Item().PaddingTop(3).Row(row =>
                {
                    row.RelativeItem().Text(t => { t.Span("الرقم: ").SemiBold(); t.Span(Ltr(v.Number)); });
                    row.RelativeItem().Text(t => { t.Span("التاريخ: ").SemiBold(); t.Span(Ltr(v.DateUtc.ToLocalTime().ToString("yyyy-MM-dd  HH:mm", Inv))); });
                });
            });

            page.Content().PaddingVertical(6).Column(col =>
            {
                col.Spacing(6);
                col.Item().Background(Shade).Padding(5).Row(row =>
                {
                    row.RelativeItem(3).Text(t => { t.Span(receipt ? "استلمنا من: " : "صرفنا إلى: ").SemiBold(); t.Span(v.PartyName); });
                    row.RelativeItem().Text(t => { t.Span("الكود: ").SemiBold(); t.Span(Ltr(v.PartyCode)); });
                });
                col.Item().Row(row =>
                {
                    row.RelativeItem().Text(t => { t.Span("المبلغ: ").SemiBold(); t.Span(Money(v.AmountSdg)).Bold(); });
                    if (v.ExchangeRate > 0)
                        row.RelativeItem().Text(t =>
                        {
                            t.Span("بالدولار: ").SemiBold();
                            t.Span("$ " + v.AmountUsd.ToString("N2", Inv) + "  (" + v.ExchangeRate.ToString("N2", Inv) + ")");
                        });
                });
                col.Item().Text(t => { t.Span("المبلغ كتابةً: ").SemiBold(); t.Span(v.AmountInWords); });
                col.Item().Table(table =>
                {
                    table.ColumnsDefinition(c =>
                    {
                        c.RelativeColumn(1.3f);
                        c.RelativeColumn(1.6f);
                        c.RelativeColumn(4.5f);
                    });
                    foreach (var title in Titles)
                        table.Cell().Background(Shade).Border(0.5f).BorderColor(Line).Padding(2).AlignCenter().Text(title).SemiBold();
                    foreach (var l in v.Lines)
                    {
                        Cell(table).AlignCenter().Text(l.Method switch
                        {
                            PaymentMethodDto.Cash => "نقداً",
                            PaymentMethodDto.BankTransfer => "تحويل بنكي",
                            _ => "شيك",
                        });
                        Cell(table).AlignLeft().Text(l.Currency == CurrencyDto.Usd ? "$ " + l.Amount.ToString("N2", Inv) : Money(l.Amount));
                        Cell(table).Text(LtrNumbers(l.Details ?? "")).FontSize(8);
                    }
                });
                if (v.Settles.Count > 0)
                    col.Item().Text(t =>
                    {
                        t.Span("سداد الفواتير: ").SemiBold();
                        t.Span(string.Join("، ", v.Settles.Select(Ltr))).FontSize(8);
                    });
                col.Item().Row(row =>
                {
                    row.RelativeItem().Text(t => { t.Span("الرصيد السابق: ").SemiBold(); t.Span(Money(v.BalanceBeforeSdg)); });
                    row.RelativeItem().Text(t => { t.Span("الرصيد الحالي: ").SemiBold(); t.Span(Money(v.BalanceAfterSdg)); });
                });
                if (!string.IsNullOrWhiteSpace(v.Notes)) col.Item().Text(t => { t.Span("ملاحظات: ").SemiBold(); t.Span(v.Notes); });
                col.Item().PaddingTop(18).Row(row =>
                {
                    row.RelativeItem().AlignCenter().Text((receipt ? "المستلم: " : "أعدّه: ") + (v.UserName ?? "") + "\n\nالتوقيع: ......................");
                    row.RelativeItem().AlignCenter().Text((receipt ? "الدافع" : "المستلم") + "\n\nالتوقيع: ......................");
                });
            });
            page.Footer().AlignCenter().Text(t =>
            {
                t.DefaultTextStyle(s => s.FontSize(7).FontColor(Colors.Grey.Darken1));
                t.Span("صفحة ");
                t.CurrentPageNumber();
                t.Span(" من ");
                t.TotalPages();
            });
        }));
    }

    private static IContainer Cell(TableDescriptor table) => table.Cell().Border(0.5f).BorderColor(Line).Padding(2).AlignMiddle();

    private static string Money(decimal value) => value.ToString("N2", Inv) + " ج.س";

    private static string Ltr(string value) => "⁦" + value + "⁩";

    /// <summary>Keeps dates and numbers with dashes (2027-01-15, B-2027) left to right inside Arabic text.</summary>
    private static string LtrNumbers(string value) => System.Text.RegularExpressions.Regex.Replace(value, @"[\w/]+(?:-[\w/]+)+", m => Ltr(m.Value));
}
