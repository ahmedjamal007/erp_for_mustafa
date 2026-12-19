using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MedicalTrading.ApiClient;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.ApiClient.Http;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Contracts.Treasury;
using MedicalTrading.Desktop.Core;
using MedicalTrading.Desktop.Modules.Inventory;
using MedicalTrading.Reporting.Pdf;

namespace MedicalTrading.Desktop.Modules.Sales;

/// <summary>Sales invoices tab: search by number / customer / date, open an invoice (details, preview, print, PDF).</summary>
public sealed partial class SalesInvoicesViewModel(SalesApi api, LocalizationService loc, InvoicePrinter printer) : ViewModelBase, ISalesTab
{
    public string Title => loc["Pos.Tab.Invoices"];

    public bool IsStale { get; private set; }

    public ObservableCollection<SalesInvoiceListItemDto> Invoices { get; } = [];

    [ObservableProperty] public partial string? Search { get; set; }
    [ObservableProperty] public partial DateTime? FromDate { get; set; } = DateTime.Today;
    [ObservableProperty] public partial DateTime? ToDate { get; set; }
    [ObservableProperty] public partial SalesInvoiceListItemDto? Selected { get; set; }
    [ObservableProperty] public partial string? Summary { get; set; }

    public void MarkStale() => IsStale = true;

    public Task LoadAsync() => FindAsync();

    [RelayCommand]
    private Task FindAsync() => RunAsync(async () =>
    {
        IsStale = false;
        var page = await api.SearchInvoicesAsync(new SalesInvoiceQuery
        {
            Search = Search, From = InvTexts.ToDate(FromDate), To = InvTexts.ToDate(ToDate), PageSize = 500,
        });
        Invoices.Clear();
        foreach (var i in page.Items) Invoices.Add(i);
        // R20: today's figures only, counted on the server (not from the list above, which follows the search).
        var today = await api.GetTodaySummaryAsync();
        Summary = string.Format(CultureInfo.CurrentCulture, loc["Pos.TodaySummary"], today.Count, today.CashCount, Numbers.Money(today.CashNetSdg),
            today.CreditCount, Numbers.Money(today.CreditNetSdg))
            + (today.ReturnCount > 0 ? string.Format(CultureInfo.CurrentCulture, loc["Ret.TodaySummary"], today.ReturnCount, Numbers.Money(today.ReturnSdg)) : "");
    }, loc);

    [RelayCommand]
    private Task OpenAsync(SalesInvoiceListItemDto? row) =>
        (row ?? Selected) is { } r ? printer.ShowInvoiceAsync(r.Id) : Task.CompletedTask;
}

/// <summary>A payment as the details window shows it.</summary>
public sealed record InvoicePaymentRow(string Method, string Amount, string AmountSdg, string Details);

/// <summary>The invoice pop-up (plan 10 §6, R14 first part): read-only details, then preview / print / save as PDF.</summary>
public sealed partial class InvoiceDetailsViewModel(SalesInvoiceDto invoice, LocalizationService loc, InvoicePrinter printer, bool justConfirmed)
    : ViewModelBase
{
    public SalesInvoiceDto Invoice { get; private set; } = invoice;
    public bool JustConfirmed { get; } = justConfirmed;

    public string TitleText => string.Format(CultureInfo.CurrentCulture, loc["Pos.InvoiceTitle"], Invoice.InvoiceNo);
    public string DateText => Invoice.ConfirmedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    public string CustomerText => $"{Invoice.CustomerCode}  {Invoice.CustomerName}" + (Invoice.CustomerMobile is { } m ? "  ·  " + m : "");
    public string RateText => Numbers.Rate(Invoice.ExchangeRate);
    public string SubtotalText => Numbers.Money(Invoice.SubtotalSdg);
    public string DiscountText => Invoice.DiscountSdg > 0
        ? "- " + Numbers.Money(Invoice.DiscountSdg) + (Invoice.DiscountType == DiscountTypeDto.Percent
            ? $" ({Invoice.DiscountValue.ToString("0.##", CultureInfo.InvariantCulture)}%)" : "")
        : "0";
    public string NetText => Numbers.Money(Invoice.NetSdg);
    public string NetUsdText => "$ " + Numbers.Money(Invoice.NetUsd);
    public string PaidText => Numbers.Money(Invoice.PaidSdg);
    public string RemainingText => Numbers.Money(Invoice.RemainingSdg);
    public string? ChangeText => Invoice.ChangeSdg > 0 ? Numbers.Money(Invoice.ChangeSdg) : null;
    public string BalanceText => string.Format(CultureInfo.CurrentCulture, loc["Pos.BalanceBeforeAfter"],
        Numbers.Money(Invoice.CustomerBalanceBeforeSdg), Numbers.Money(Invoice.CustomerBalanceAfterSdg));
    public string PrintedText => Invoice.PrintCount == 0 ? loc["Pos.NotPrinted"]
        : string.Format(CultureInfo.CurrentCulture, loc["Pos.PrintedTimes"], Invoice.PrintCount);

    public IReadOnlyList<InvoicePaymentRow> Payments => [.. Invoice.Payments.Select(p => new InvoicePaymentRow(
        loc[$"Pos.Method.{p.Method}"],
        p.Currency == CurrencyDto.Usd ? "$ " + Numbers.Money(p.Amount) : Numbers.Money(p.Amount),
        Numbers.Money(p.AmountSdg),
        string.Join("  ·  ", new[]
        {
            p.BankName, p.ChequeNo is null ? null : loc["Pos.ChequeNo"] + " " + p.ChequeNo,
            p.ChequeDate is { } d ? InvTexts.Date(d) : null, p.BankAccount,
            p.TransactionNo is null ? null : loc["Pos.TransactionNo"] + " " + p.TransactionNo,
            p.ChequeStatus is { } s ? loc[$"Pos.ChequeStatus.{s}"] : null, p.Notes,
        }.Where(x => !string.IsNullOrWhiteSpace(x)))))];

    [RelayCommand]
    private Task PreviewAsync() => RunAsync(() => printer.PreviewAsync(Invoice.Id), loc);

    [RelayCommand]
    private Task PrintAsync() => RunAsync(async () =>
    {
        if (await printer.PrintAsync(Invoice.Id)) await RefreshAsync();
    }, loc);

    [RelayCommand]
    private Task SavePdfAsync() => RunAsync(async () =>
    {
        if (await printer.SavePdfAsync(Invoice.Id, Invoice.InvoiceNo)) await RefreshAsync();
    }, loc);

    /// <summary>Plan 14: users with sales.returns can start a return of this invoice from here.</summary>
    public bool CanReturn => printer.CanReturn;

    /// <summary>The window closes, then the Returns tab opens on this invoice.</summary>
    public event EventHandler? CloseRequested;

    [RelayCommand]
    private void Return()
    {
        CloseRequested?.Invoke(this, EventArgs.Empty);
        printer.RequestReturn(Invoice.InvoiceNo);
    }

    private async Task RefreshAsync()
    {
        Invoice = await printer.GetAsync(Invoice.Id);
        OnPropertyChanged(nameof(PrintedText));
    }
}

/// <summary>Opens invoices and prints them (A4, QuestPDF). A real print or saved PDF is counted by the server; the preview is not.</summary>
public sealed class InvoicePrinter(SalesApi api, IInvoicePdf pdf, LocalizationService loc, Dialogs dialogs, AuthSession session,
    SalesNavigation navigation)
{
    public bool CanReturn => session.Has(Permissions.Sales.Returns);

    public void RequestReturn(string invoiceNo) => navigation.RequestReturn(invoiceNo);

    public Task<SalesInvoiceDto> GetAsync(long id) => api.GetInvoiceAsync(id);

    /// <summary>The details window (from POS after Confirm, the invoices list, or the customer statement).</summary>
    public async Task ShowInvoiceAsync(long id, bool justConfirmed = false)
    {
        try
        {
            var invoice = await api.GetInvoiceAsync(id);
            var window = new InvoiceWindow(new InvoiceDetailsViewModel(invoice, loc, this, justConfirmed))
            {
                Owner = System.Windows.Application.Current?.MainWindow,
            };
            window.ShowDialog();
        }
        catch (ApiConnectionException ex) { dialogs.Error(string.Format(CultureInfo.CurrentCulture, loc["Error.Connection"], ex.Server)); }
        catch (ApiException ex) { dialogs.Error(ex.Message); }
    }

    public async Task PreviewAsync(long id)
    {
        var model = await api.PreviewAsync(id);
        var pages = await Task.Run(() => pdf.Pages(model, 110));
        var window = new InvoicePreviewWindow([.. pages.Select(PrintPages.ToImage)],
            string.Format(CultureInfo.CurrentCulture, loc["Pos.PreviewTitle"], model.Invoice.InvoiceNo))
        {
            Owner = System.Windows.Application.Current?.Windows.OfType<Window>().LastOrDefault(w => w.IsActive)
                    ?? System.Windows.Application.Current?.MainWindow,
        };
        window.ShowDialog();
    }

    /// <returns>True when printed (the print was counted).</returns>
    public async Task<bool> PrintAsync(long id)
    {
        if (!await CheckReprintAsync(id)) return false;
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true) return false;
        var model = await api.PrintAsync(id);
        var pages = await Task.Run(() => pdf.Pages(model, 200));
        PrintPages.Print(dialog, pages, model.Invoice.InvoiceNo);
        return true;
    }

    /// <returns>True when saved (counted as a print: the file can be printed).</returns>
    public async Task<bool> SavePdfAsync(long id, string invoiceNo)
    {
        if (!await CheckReprintAsync(id)) return false;
        var path = dialogs.SaveFile(loc["Common.PdfFilter"], invoiceNo + ".pdf");
        if (path is null) return false;
        var model = await api.PrintAsync(id);
        var bytes = await Task.Run(() => pdf.Pdf(model));
        await File.WriteAllBytesAsync(path, bytes);
        return true;
    }

    /// <summary>A second print is a copy («نسخة») and needs the reprint permission: say so before the printer dialog.</summary>
    private async Task<bool> CheckReprintAsync(long id)
    {
        var invoice = await api.GetInvoiceAsync(id);
        if (invoice.PrintCount == 0) return true;
        if (!session.Has(Permissions.Sales.Reprint))
        {
            dialogs.Error(loc["Pos.NoReprint"]);
            return false;
        }
        return dialogs.Confirm(string.Format(CultureInfo.CurrentCulture, loc["Pos.ConfirmReprint"], invoice.InvoiceNo, invoice.PrintCount));
    }

}

/// <summary>Printing PDF pages rendered as PNG through the Windows print dialog (invoices, return vouchers).</summary>
public static class PrintPages
{
    public static void Print(PrintDialog dialog, IReadOnlyList<byte[]> pages, string name)
    {
        ArgumentNullException.ThrowIfNull(dialog);
        ArgumentNullException.ThrowIfNull(pages);
        var document = new FixedDocument();
        var size = new Size(dialog.PrintableAreaWidth > 0 ? dialog.PrintableAreaWidth : 793.7, dialog.PrintableAreaHeight > 0 ? dialog.PrintableAreaHeight : 1122.5);
        document.DocumentPaginator.PageSize = size;
        foreach (var png in pages)
        {
            var page = new FixedPage { Width = size.Width, Height = size.Height };
            page.Children.Add(new System.Windows.Controls.Image { Source = ToImage(png), Width = size.Width, Height = size.Height, Stretch = System.Windows.Media.Stretch.Uniform });
            var content = new PageContent();
            ((System.Windows.Markup.IAddChild)content).AddChild(page);
            document.Pages.Add(content);
        }
        dialog.PrintDocument(document.DocumentPaginator, name);
    }

    public static BitmapImage ToImage(byte[] png)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(png);
        image.EndInit();
        image.Freeze();
        return image;
    }
}
