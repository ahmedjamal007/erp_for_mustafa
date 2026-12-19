using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MedicalTrading.ApiClient;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Contracts.Suppliers;
using MedicalTrading.Contracts.Treasury;
using MedicalTrading.Desktop.Core;
using MedicalTrading.Desktop.Modules.Inventory;

namespace MedicalTrading.Desktop.Modules.Suppliers;

/// <summary>An unpaid invoice of the supplier, with a tick and the amount to settle (in the invoice's currency).</summary>
public sealed partial class UnpaidInvoiceRow : ObservableObject
{
    public UnpaidInvoiceRow(PurchaseInvoiceListItemDto invoice) => Invoice = invoice;

    public PurchaseInvoiceListItemDto Invoice { get; }
    public string CurrencyText => SupTexts.Currency(Invoice.Currency);

    [ObservableProperty] public partial bool IsChecked { get; set; }
    [ObservableProperty] public partial string? AmountText { get; set; }

    partial void OnIsCheckedChanged(bool value) =>
        AmountText = value ? Invoice.Remaining.ToString("0.##", CultureInfo.InvariantCulture) : null;

    public decimal Amount => IsChecked && Numbers.TryParseDecimal(AmountText, out var a) && a > 0 ? Math.Min(decimal.Round(a, 2), Invoice.Remaining) : 0;

    public decimal AmountSdg(decimal? rate) => Invoice.Currency == CurrencyDto.Sdg ? Amount : rate is > 0 ? decimal.Round(Amount * rate.Value, 2) : 0;
}

/// <summary>
/// Pay a supplier, سداد مورد (plan 11 §5): tick the invoices to settle (A14) or "Pay all", then cash / transfers / our cheques.
/// What is left settles the oldest invoices, then stays as the supplier's credit. The voucher (سند صرف) can be printed at once.
/// </summary>
public sealed partial class SupplierPayViewModel : ViewModelBase, ISuppliersTab
{
    private readonly SuppliersApi _api;
    private readonly LocalizationService _loc;
    private readonly Dialogs _dialogs;
    private readonly VoucherPrinter _printer;
    private Guid _requestId = Guid.NewGuid();

    public SupplierPayViewModel(SuppliersApi api, LocalizationService loc, Dialogs dialogs, VoucherPrinter printer)
    {
        _api = api;
        _loc = loc;
        _dialogs = dialogs;
        _printer = printer;
        SupplierSearch = new PartySearch(async (q, ct) => [.. (await api.LookupAsync(q, ct)).Select(SupTexts.Suggestion)], loc)
        {
            Hint = loc["Sup.SearchHint"],
        };
        SupplierSearch.Chosen += (_, s) => _ = ShowSupplierAsync(s.Id);
        Payments = new PaymentRowsViewModel(PaymentSide.WePay, loc);
        Payments.TotalChanged += (_, _) =>
        {
            UpdateSummary();
            SaveCommand.NotifyCanExecuteChanged();
        };
    }

    /// <summary>A payment was saved (the payments list reloads).</summary>
    public event EventHandler? Paid;

    public string Title => _loc["Sup.Tab.Pay"];
    public PartySearch SupplierSearch { get; }
    public PaymentRowsViewModel Payments { get; }
    public ObservableCollection<UnpaidInvoiceRow> Invoices { get; } = [];

    [ObservableProperty] public partial long? SupplierId { get; set; }
    [ObservableProperty] public partial string? SupplierTitle { get; set; }
    [ObservableProperty] public partial string? BalanceText { get; set; }
    [ObservableProperty] public partial DateTime? PaymentDate { get; set; } = DateTime.Today;
    [ObservableProperty] public partial string? Notes { get; set; }
    [ObservableProperty] public partial string? Summary { get; set; }
    [ObservableProperty] public partial string? CashText { get; set; }
    [ObservableProperty] public partial string? StatusMessage { get; set; }
    [ObservableProperty] public partial SupplierPaymentDto? LastPayment { get; set; }

    public bool HasSupplier => SupplierId is not null;
    public bool HasLastPayment => LastPayment is not null;

    partial void OnSupplierIdChanged(long? value) => OnPropertyChanged(nameof(HasSupplier));
    partial void OnLastPaymentChanged(SupplierPaymentDto? value) => OnPropertyChanged(nameof(HasLastPayment));

    public Task LoadAsync() => RunAsync(LoadOptionsAsync, _loc);

    private async Task LoadOptionsAsync()
    {
        Payments.Options = await _api.GetPaymentOptionsAsync();
        CashText = string.Format(CultureInfo.CurrentCulture, _loc["Pay.CashBox"], Numbers.Money(Payments.Options.CashBoxSdg),
                       Numbers.Money(Payments.Options.CashBoxUsd))
                   + (Payments.Rate is { } rate ? "  ·  " + string.Format(CultureInfo.CurrentCulture, _loc["Pay.TodayRate"], Numbers.Rate(rate)) : "");
    }

    public Task ShowSupplierAsync(long id)
    {
        SupplierId = id;
        LastPayment = null;
        StatusMessage = null;
        return RunAsync(LoadSupplierAsync, _loc);
    }

    private async Task LoadSupplierAsync()
    {
        if (SupplierId is not { } id) return;
        var s = await _api.GetAsync(id);
        SupplierTitle = $"{s.Code}  {s.Name}";
        SupplierSearch.SetText(s.Name);
        BalanceText = SupTexts.Balance(_loc, s.BalanceSdg, s.BalanceUsd);
        foreach (var r in Invoices) r.PropertyChanged -= OnInvoiceChanged;
        Invoices.Clear();
        foreach (var i in await _api.GetUnpaidInvoicesAsync(id))
        {
            var row = new UnpaidInvoiceRow(i);
            row.PropertyChanged += OnInvoiceChanged;
            Invoices.Add(row);
        }
        UpdateSummary();
    }

    private void OnInvoiceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => UpdateSummary();

    /// <summary>
    /// Ticks every unpaid invoice and puts their total (in SDG at today's rate) into the payment row whose method and currency were chosen
    /// (plan 12 §3b: no row is made as cash by itself).
    /// </summary>
    [RelayCommand]
    private void PayAll()
    {
        ErrorMessage = null;
        foreach (var r in Invoices) r.IsChecked = true;
        var total = Invoices.Sum(r => r.AmountSdg(Payments.Rate));
        if (total > 0 && !Payments.FillDue(total)) ErrorMessage = _loc["Pay.ChooseMethodCurrency"];
    }

    /// <summary>Every payment row has its method and currency (plan 12 §3b).</summary>
    private bool CanSave() => Payments.IsComplete;

    [RelayCommand]
    private void ClearAll()
    {
        foreach (var r in Invoices) r.IsChecked = false;
        Payments.Clear();
    }

    private void UpdateSummary()
    {
        var chosen = Invoices.Where(r => r.IsChecked).ToList();
        var chosenSdg = chosen.Sum(r => r.AmountSdg(Payments.Rate));
        var paying = Payments.TotalSdg;
        var text = string.Format(CultureInfo.CurrentCulture, _loc["Sup.PaySummary"], chosen.Count, Numbers.Money(chosenSdg), Numbers.Money(paying));
        if (paying > chosenSdg && paying > 0) text += Environment.NewLine + _loc["Sup.PayLeftover"];
        Summary = text;
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private Task SaveAsync()
    {
        StatusMessage = ErrorMessage = null;
        if (SupplierId is not { } supplierId) return Task.CompletedTask;
        var parts = Payments.ToSupplierParts();
        if (parts.Count == 0)
        {
            ErrorMessage = _loc["Pay.NoAmount"];
            return Task.CompletedTask;
        }
        if (!_dialogs.Confirm(string.Format(CultureInfo.CurrentCulture, _loc["Sup.ConfirmPay"], Numbers.Money(Payments.TotalSdg), SupplierTitle)))
            return Task.CompletedTask;
        var allocations = Invoices.Where(r => r.Amount > 0).Select(r => new AllocationInput(r.Invoice.Id, r.Amount)).ToList();
        var request = new CreateSupplierPaymentRequest(supplierId, InvTexts.ToDate(PaymentDate) ?? DateOnly.FromDateTime(DateTime.Today), Notes, parts,
            allocations, _requestId);
        return RunAsync(async () =>
        {
            var payment = await _api.CreatePaymentAsync(request);
            _requestId = Guid.NewGuid();
            Payments.Clear();
            Notes = null;
            LastPayment = payment;
            await LoadOptionsAsync();
            await LoadSupplierAsync();
            StatusMessage = string.Format(CultureInfo.CurrentCulture, _loc["Sup.Paid"], payment.PaymentNo, Numbers.Money(payment.ValueSdg))
                            + (payment.UnallocatedSdg > 0
                                ? "  " + string.Format(CultureInfo.CurrentCulture, _loc["Sup.CreditLeft"], Numbers.Money(payment.UnallocatedSdg)) : "");
            Paid?.Invoke(this, EventArgs.Empty);
            if (_dialogs.Confirm(string.Format(CultureInfo.CurrentCulture, _loc["Pay.AskPrint"], payment.PaymentNo)))
                await _printer.PrintAsync(() => _api.PrintPaymentAsync(payment.Id));
        }, _loc);
    }

    [RelayCommand]
    private Task PreviewLastAsync() => LastPayment is { } p ? _printer.PreviewAsync(() => _api.PreviewPaymentAsync(p.Id)) : Task.CompletedTask;

    [RelayCommand]
    private Task PrintLastAsync() => LastPayment is { } p ? _printer.PrintAsync(() => _api.PrintPaymentAsync(p.Id)) : Task.CompletedTask;

    [RelayCommand]
    private Task SaveLastPdfAsync() => LastPayment is { } p ? _printer.SavePdfAsync(() => _api.PrintPaymentAsync(p.Id), p.PaymentNo) : Task.CompletedTask;
}

/// <summary>A payment part with display texts.</summary>
public sealed record PaymentPartRow(string Method, string Amount, string? Details, string? Status);

/// <summary>Supplier payments list (plan 11 §5): by supplier and period, with the voucher preview / print / PDF.</summary>
public sealed partial class SupplierPaymentsViewModel : ViewModelBase, ISuppliersTab
{
    private readonly SuppliersApi _api;
    private readonly LocalizationService _loc;
    private readonly VoucherPrinter _printer;
    private readonly AuthSession _session;
    private long? _supplierId;

    public SupplierPaymentsViewModel(SuppliersApi api, LocalizationService loc, VoucherPrinter printer, AuthSession session)
    {
        _api = api;
        _loc = loc;
        _printer = printer;
        _session = session;
        SupplierSearch = new PartySearch(async (q, ct) => [.. (await api.LookupAsync(q, ct)).Select(SupTexts.Suggestion)], loc)
        {
            Hint = loc["Sup.SearchHint"],
        };
        SupplierSearch.Chosen += (_, s) =>
        {
            _supplierId = s.Id;
            _ = FindAsync();
        };
    }

    public string Title => _loc["Sup.Tab.Payments"];
    public bool CanPrint => _session.Has(Permissions.Suppliers.Pay);
    public PartySearch SupplierSearch { get; }
    public ObservableCollection<SupplierPaymentDto> Items { get; } = [];
    public ObservableCollection<PaymentPartRow> Parts { get; } = [];

    [ObservableProperty] public partial string? Search { get; set; }
    [ObservableProperty] public partial DateTime? FromDate { get; set; }
    [ObservableProperty] public partial DateTime? ToDate { get; set; }
    [ObservableProperty] public partial SupplierPaymentDto? Selected { get; set; }
    [ObservableProperty] public partial string? SettlesText { get; set; }
    [ObservableProperty] public partial string? Summary { get; set; }

    public Task LoadAsync() => FindAsync();

    public void Refresh() => _ = FindAsync();

    partial void OnSelectedChanged(SupplierPaymentDto? value)
    {
        Parts.Clear();
        SettlesText = null;
        if (value is null) return;
        foreach (var p in value.Parts)
            Parts.Add(new PaymentPartRow(_loc[$"Pos.Method.{p.Method}"], $"{Numbers.Money(p.Amount)} {SupTexts.Currency(p.Currency)}",
                string.Join("  ·  ", new[] { p.Account, p.ChequeNo, p.ChequeDate is { } d ? InvTexts.Date(d) : null, p.TransactionNo }
                    .Where(x => !string.IsNullOrEmpty(x))),
                p.ChequeStatus is { } s ? _loc[$"Pos.ChequeStatus.{s}"] : null));
        SettlesText = value.Allocations.Count == 0 ? _loc["Sup.NoSettles"]
            : string.Join("،  ", value.Allocations.Select(a => $"{a.InvoiceNo} ({Numbers.Money(a.Amount)} {SupTexts.Currency(a.Currency)})"));
        if (value.UnallocatedSdg > 0)
            SettlesText += Environment.NewLine + string.Format(CultureInfo.CurrentCulture, _loc["Sup.CreditLeft"], Numbers.Money(value.UnallocatedSdg));
    }

    [RelayCommand]
    private Task FindAsync() => RunAsync(async () =>
    {
        if (string.IsNullOrWhiteSpace(SupplierSearch.SearchText)) _supplierId = null;
        var page = await _api.SearchPaymentsAsync(new SupplierPaymentQuery
        {
            Search = Search, SupplierId = _supplierId, From = InvTexts.ToDate(FromDate), To = InvTexts.ToDate(ToDate), PageSize = 500,
        });
        Items.Clear();
        foreach (var p in page.Items) Items.Add(p);
        Summary = string.Format(CultureInfo.CurrentCulture, _loc["Sup.PaymentsSummary"], page.TotalCount, Numbers.Money(page.Items.Sum(p => p.ValueSdg)));
    }, _loc);

    [RelayCommand]
    private void ClearFilters()
    {
        Search = null;
        SupplierSearch.SetText(null);
        _supplierId = null;
        FromDate = ToDate = null;
        _ = FindAsync();
    }

    [RelayCommand]
    private Task PreviewAsync() => Selected is { } p ? _printer.PreviewAsync(() => _api.PreviewPaymentAsync(p.Id)) : Task.CompletedTask;

    [RelayCommand]
    private Task PrintAsync() => Selected is { } p ? _printer.PrintAsync(() => _api.PrintPaymentAsync(p.Id)) : Task.CompletedTask;

    [RelayCommand]
    private Task SavePdfAsync() => Selected is { } p ? _printer.SavePdfAsync(() => _api.PrintPaymentAsync(p.Id), p.PaymentNo) : Task.CompletedTask;
}
