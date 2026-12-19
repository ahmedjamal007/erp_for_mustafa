using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Desktop.Core;
using MedicalTrading.Desktop.Modules.Inventory;
using MedicalTrading.Reporting.Pdf;

namespace MedicalTrading.Desktop.Modules.Sales;

/// <summary>One invoice line on the Returns tab: what was sold and already returned, and what the user returns now.</summary>
public sealed partial class ReturnLineRow : ObservableObject
{
    private readonly Action _changed;

    public ReturnLineRow(ReturnInvoiceLineDto line, Action changed)
    {
        Line = line;
        _changed = changed;
    }

    public ReturnInvoiceLineDto Line { get; }
    public string Code => Line.ProductCode;
    public string Product => Line.ProductNameAr;
    public string BatchText => Line.ExpiryDate is { } e ? $"{Line.BatchNo}  ·  {InvTexts.Date(e)}" : Line.BatchNo;
    public string SoldText => Pieces(Line.Quantity, Line.BonusQuantity);
    public string ReturnedText => Pieces(Line.ReturnedQuantity, Line.ReturnedBonus);
    public string ReturnableText => Pieces(Line.ReturnableQuantity, Line.ReturnableBonus);
    public string PriceText => Numbers.Money(Line.UnitPriceSdg);
    public bool HasBonus => Line.ReturnableBonus > 0;
    public bool CanReturn => Line.ReturnableQuantity + Line.ReturnableBonus > 0;

    [ObservableProperty] public partial string? QuantityText { get; set; }
    [ObservableProperty] public partial string? BonusText { get; set; }
    [ObservableProperty] public partial string? ValueText { get; set; }

    partial void OnQuantityTextChanged(string? value) => _changed();
    partial void OnBonusTextChanged(string? value) => _changed();

    /// <summary>-1 when it cannot be read; empty = 0.</summary>
    public int Quantity => Read(QuantityText);
    public int Bonus => Read(BonusText);
    public bool IsValid => Quantity >= 0 && Bonus >= 0 && Quantity <= Line.ReturnableQuantity && Bonus <= Line.ReturnableBonus;
    public bool HasReturn => Quantity > 0 || Bonus > 0;

    public void FillAll()
    {
        QuantityText = Line.ReturnableQuantity > 0 ? Line.ReturnableQuantity.ToString(CultureInfo.InvariantCulture) : null;
        BonusText = Line.ReturnableBonus > 0 ? Line.ReturnableBonus.ToString(CultureInfo.InvariantCulture) : null;
    }

    private static int Read(string? text) =>
        string.IsNullOrWhiteSpace(text) ? 0 : int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1;

    private static string Pieces(int paid, int bonus) => bonus > 0 ? $"{paid} + {bonus}" : paid.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// Returns tab (plan 14, R24): open an invoice by its number, choose the items and quantities (or all), an optional reason, see what
/// lowers the debt and what is refunded in cash, confirm, print the return voucher. Below: the returns of a period.
/// </summary>
public sealed partial class ReturnsViewModel(SalesApi api, IReturnPdf pdf, LocalizationService loc, Dialogs dialogs) : ViewModelBase, ISalesTab
{
    private Guid _requestId = Guid.NewGuid();

    public string Title => loc["Ret.Tab"];

    public ObservableCollection<ReturnLineRow> Lines { get; } = [];
    public ObservableCollection<SalesReturnListItemDto> Returns { get; } = [];

    [ObservableProperty] public partial string? InvoiceNoText { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasInvoice))] public partial ReturnInvoiceDto? Invoice { get; set; }
    [ObservableProperty] public partial string? Reason { get; set; }
    [ObservableProperty] public partial string? InvoiceTitle { get; set; }
    [ObservableProperty] public partial string? InvoiceDetails { get; set; }
    [ObservableProperty] public partial string? ValueText { get; set; }
    [ObservableProperty] public partial string? SplitText { get; set; }
    [ObservableProperty] public partial string? LineError { get; set; }
    [ObservableProperty] public partial string? StatusMessage { get; set; }
    [ObservableProperty] public partial string? Search { get; set; }
    [ObservableProperty] public partial DateTime? FromDate { get; set; } = DateTime.Today;
    [ObservableProperty] public partial DateTime? ToDate { get; set; } = DateTime.Today;
    [ObservableProperty] public partial SalesReturnListItemDto? SelectedReturn { get; set; }

    public bool HasInvoice => Invoice is not null;

    public Task LoadAsync() => FindReturnsAsync();

    /// <summary>From the invoice window's "Return" button.</summary>
    public Task OpenInvoiceAsync(string invoiceNo)
    {
        InvoiceNoText = invoiceNo;
        return OpenAsync();
    }

    // ------------------------------------------------------------ the invoice

    [RelayCommand]
    private Task OpenAsync()
    {
        StatusMessage = ErrorMessage = null;
        if (string.IsNullOrWhiteSpace(InvoiceNoText))
        {
            ErrorMessage = loc["Ret.EnterInvoiceNo"];
            return Task.CompletedTask;
        }
        return RunAsync(async () => Show(await api.GetInvoiceForReturnAsync(InvoiceNoText)), loc);
    }

    private void Show(ReturnInvoiceDto invoice)
    {
        Invoice = invoice;
        _requestId = Guid.NewGuid();
        Reason = null;
        Lines.Clear();
        foreach (var l in invoice.Lines) Lines.Add(new ReturnLineRow(l, Recalculate));
        InvoiceTitle = string.Format(CultureInfo.CurrentCulture, loc["Ret.InvoiceTitle"], invoice.InvoiceNo,
            invoice.ConfirmedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), $"{invoice.CustomerCode}  {invoice.CustomerName}",
            invoice.CashierName ?? "-");
        InvoiceDetails = string.Format(CultureInfo.CurrentCulture, loc["Ret.InvoiceDetails"], Numbers.Money(invoice.NetSdg), Numbers.Money(invoice.PaidSdg),
            Numbers.Money(invoice.OpenSdg), Numbers.Money(invoice.ReturnedSdg), Numbers.Rate(invoice.ExchangeRate));
        if (Lines.All(l => !l.CanReturn)) StatusMessage = loc["Ret.NothingLeft"];
        Recalculate();
    }

    [RelayCommand]
    private void Clear()
    {
        Invoice = null;
        InvoiceNoText = Reason = ValueText = SplitText = LineError = StatusMessage = ErrorMessage = null;
        InvoiceTitle = InvoiceDetails = null;
        Lines.Clear();
        ConfirmCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void ReturnAll()
    {
        foreach (var l in Lines) l.FillAll();
    }

    /// <summary>The live summary, with the same rules as the server (<see cref="ReturnMath"/>).</summary>
    private void Recalculate()
    {
        ConfirmCommand.NotifyCanExecuteChanged();
        if (Invoice is not { } invoice)
            return;
        var bad = Lines.FirstOrDefault(l => !l.IsValid);
        LineError = bad is null ? null : string.Format(CultureInfo.CurrentCulture, loc["Ret.BadLine"], bad.Product, bad.ReturnableText);
        foreach (var l in Lines)
            l.ValueText = l.IsValid && l.HasReturn ? Numbers.Money(ReturnMath.LineValue(l.Quantity, l.Line.UnitPriceSdg, invoice.SubtotalSdg, invoice.NetSdg)) : null;
        var (value, debt, refund) = Totals(invoice);
        if (value <= 0 && !Lines.Any(l => l.IsValid && l.HasReturn))
        {
            ValueText = SplitText = null;
            return;
        }
        ValueText = string.Format(CultureInfo.CurrentCulture, loc["Ret.Value"], Numbers.Money(value),
            Numbers.Money(SalesMath.ToUsd(value, invoice.ExchangeRate)), Numbers.Rate(invoice.ExchangeRate));
        SplitText = string.Format(CultureInfo.CurrentCulture, loc["Ret.Split"], Numbers.Money(debt), Numbers.Money(refund));
    }

    private (decimal Value, decimal Debt, decimal Refund) Totals(ReturnInvoiceDto invoice)
    {
        var chosen = Lines.Where(l => l.IsValid && l.HasReturn).ToList();
        var empties = Lines.All(l => l.IsValid && l.Quantity >= l.Line.ReturnableQuantity && l.Bonus >= l.Line.ReturnableBonus);
        var value = ReturnMath.Total(chosen.Select(l => ReturnMath.LineValue(l.Quantity, l.Line.UnitPriceSdg, invoice.SubtotalSdg, invoice.NetSdg)),
            empties && chosen.Count > 0, invoice.NetSdg, invoice.ReturnedSdg);
        var (debt, refund) = ReturnMath.Split(value, invoice.OpenSdg);
        return (value, debt, refund);
    }

    private bool CanConfirm() => Invoice is not null && Lines.All(l => l.IsValid) && Lines.Any(l => l.HasReturn);

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private Task ConfirmAsync()
    {
        if (Invoice is not { } invoice) return Task.CompletedTask;
        StatusMessage = ErrorMessage = null;
        var (value, debt, refund) = Totals(invoice);
        var question = string.Format(CultureInfo.CurrentCulture, loc["Ret.ConfirmQuestion"], invoice.InvoiceNo, Numbers.Money(value), Numbers.Money(debt),
            Numbers.Money(refund));
        if (!dialogs.Confirm(question)) return Task.CompletedTask;
        var request = new CreateSalesReturnRequest(invoice.InvoiceId,
            [.. Lines.Where(l => l.HasReturn).Select(l => new ReturnLineInput(l.Line.InvoiceLineId, l.Quantity, l.Bonus))], Reason, _requestId);
        return RunAsync(async () =>
        {
            var saved = await api.CreateReturnAsync(request);
            _requestId = Guid.NewGuid();
            Show(await api.GetInvoiceForReturnAsync(invoice.InvoiceNo));
            StatusMessage = string.Format(CultureInfo.CurrentCulture, loc["Ret.Saved"], saved.ReturnNo, Numbers.Money(saved.DebtReducedSdg),
                Numbers.Money(saved.RefundSdg));
            await FindReturnsCoreAsync();
            if (dialogs.Confirm(string.Format(CultureInfo.CurrentCulture, loc["Ret.PrintNow"], saved.ReturnNo))) await PrintCoreAsync(saved.Id);
        }, loc);
    }

    // ------------------------------------------------------------ the returns of a period

    [RelayCommand]
    private Task FindReturnsAsync() => RunAsync(FindReturnsCoreAsync, loc);

    private async Task FindReturnsCoreAsync()
    {
        var page = await api.SearchReturnsAsync(new SalesReturnQuery
        {
            Search = Search, From = InvTexts.ToDate(FromDate), To = InvTexts.ToDate(ToDate), PageSize = 500,
        });
        Returns.Clear();
        foreach (var r in page.Items) Returns.Add(r);
    }

    [RelayCommand]
    private Task PreviewAsync(SalesReturnListItemDto? row)
    {
        if ((row ?? SelectedReturn) is not { } r) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            var model = await api.PreviewReturnAsync(r.Id);
            var pages = await Task.Run(() => pdf.Pages(model, 110));
            var window = new InvoicePreviewWindow([.. pages.Select(PrintPages.ToImage)],
                string.Format(CultureInfo.CurrentCulture, loc["Ret.PreviewTitle"], model.Return.ReturnNo))
            {
                Owner = Application.Current?.MainWindow,
            };
            window.ShowDialog();
        }, loc);
    }

    [RelayCommand]
    private Task PrintAsync() => SelectedReturn is { } r ? RunAsync(() => PrintCoreAsync(r.Id), loc) : Task.CompletedTask;

    private async Task PrintCoreAsync(long id)
    {
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true) return;
        var model = await api.PrintReturnAsync(id);
        var pages = await Task.Run(() => pdf.Pages(model, 200));
        PrintPages.Print(dialog, pages, model.Return.ReturnNo);
    }

    [RelayCommand]
    private Task SavePdfAsync()
    {
        if (SelectedReturn is not { } r) return Task.CompletedTask;
        var path = dialogs.SaveFile(loc["Common.PdfFilter"], r.ReturnNo + ".pdf");
        if (path is null) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            var model = await api.PrintReturnAsync(r.Id);
            await File.WriteAllBytesAsync(path, await Task.Run(() => pdf.Pdf(model)));
        }, loc);
    }

    /// <summary>Opens the invoice of the chosen return on this tab.</summary>
    [RelayCommand]
    private Task OpenReturnInvoiceAsync(SalesReturnListItemDto? row) =>
        (row ?? SelectedReturn) is { } r ? OpenInvoiceAsync(r.InvoiceNo) : Task.CompletedTask;
}
