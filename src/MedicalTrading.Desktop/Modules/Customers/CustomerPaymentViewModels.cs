using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.Contracts.Customers;
using MedicalTrading.Contracts.Treasury;
using MedicalTrading.Desktop.Core;
using MedicalTrading.Desktop.Modules.Inventory;

namespace MedicalTrading.Desktop.Modules.Customers;

/// <summary>A payment part with display texts.</summary>
public sealed record CustomerPartRow(string Method, string Amount, string? Details, string? Status);

/// <summary>
/// Customer debt payment, سداد مديونية عميل (plan 11 §5b): find the customer, see the debt and the open invoices, take cash / transfers /
/// cheques (a cheque counts when it clears), then print the receipt (سند قبض).
/// </summary>
public sealed partial class CustomerDebtPaymentViewModel : ViewModelBase, ICustomersTab
{
    private readonly CustomersApi _api;
    private readonly LocalizationService _loc;
    private readonly Dialogs _dialogs;
    private readonly VoucherPrinter _printer;
    private Guid _requestId = Guid.NewGuid();
    private decimal _max;

    public CustomerDebtPaymentViewModel(CustomersApi api, LocalizationService loc, Dialogs dialogs, VoucherPrinter printer)
    {
        _api = api;
        _loc = loc;
        _dialogs = dialogs;
        _printer = printer;
        CustomerSearch = new PartySearch(async (q, ct) => [.. (await api.PaymentLookupAsync(q, ct)).Where(c => c.IsActive).Select(c =>
            new PartySuggestion(c.Id, c.Name, string.Join("  ·  ", new[] { c.Code, c.Mobile }.Where(x => !string.IsNullOrEmpty(x))),
                c.Overdue is { } o ? string.Format(CultureInfo.CurrentCulture, loc["Cust.OverdueBadge"], o.Days) : null, Numbers.Money(c.BalanceSdg), c))], loc)
        {
            Hint = loc["Cust.SearchHint"],
        };
        CustomerSearch.Chosen += (_, c) => _ = ShowCustomerAsync(c.Id);
        Payments = new PaymentRowsViewModel(PaymentSide.CustomerPays, loc);
        Payments.TotalChanged += (_, _) => SaveCommand.NotifyCanExecuteChanged();
    }

    public string Title => _loc["Cust.Tab.Payment"];
    public PartySearch CustomerSearch { get; }
    public PaymentRowsViewModel Payments { get; }
    public ObservableCollection<CustomerOpenInvoiceDto> OpenInvoices { get; } = [];
    public ObservableCollection<CustomerPaymentDto> Recent { get; } = [];
    public ObservableCollection<CustomerPartRow> Parts { get; } = [];

    [ObservableProperty] public partial long? CustomerId { get; set; }
    [ObservableProperty] public partial string? CustomerTitle { get; set; }
    [ObservableProperty] public partial string? BalanceText { get; set; }
    [ObservableProperty] public partial string? MaxText { get; set; }
    [ObservableProperty] public partial string? OverdueWarning { get; set; }
    [ObservableProperty] public partial string? Notes { get; set; }
    [ObservableProperty] public partial string? StatusMessage { get; set; }
    [ObservableProperty] public partial CustomerPaymentDto? Selected { get; set; }

    public bool HasCustomer => CustomerId is not null;

    partial void OnCustomerIdChanged(long? value) => OnPropertyChanged(nameof(HasCustomer));

    partial void OnSelectedChanged(CustomerPaymentDto? value)
    {
        Parts.Clear();
        if (value is null) return;
        foreach (var p in value.Parts)
            Parts.Add(new CustomerPartRow(_loc[$"Pos.Method.{p.Method}"], $"{Numbers.Money(p.Amount)} {(p.Currency == CurrencyDto.Usd ? "USD" : "SDG")}",
                string.Join("  ·  ", new[] { p.Bank, p.Account, p.ChequeNo, p.ChequeDate is { } d ? InvTexts.Date(d) : null, p.TransactionNo }
                    .Where(x => !string.IsNullOrEmpty(x))),
                p.ChequeStatus is { } s ? _loc[$"Pos.ChequeStatus.{s}"] : null));
    }

    public Task LoadAsync() => RunAsync(async () => Payments.Options = await _api.GetPaymentOptionsAsync(), _loc);

    public Task ShowCustomerAsync(long id)
    {
        CustomerId = id;
        StatusMessage = null;
        return RunAsync(LoadCustomerAsync, _loc);
    }

    private async Task LoadCustomerAsync()
    {
        if (CustomerId is not { } id) return;
        var d = await _api.GetDebtAsync(id);
        CustomerTitle = $"{d.Code}  {d.Name}";
        CustomerSearch.SetText(d.Name);
        BalanceText = CustTexts.Balance(_loc, d.BalanceSdg, d.BalanceUsd);
        _max = d.MaxPaymentSdg;
        MaxText = string.Format(CultureInfo.CurrentCulture, _loc["Cust.MaxPayment"], Numbers.Money(d.MaxPaymentSdg))
                  + (d.PendingChequesSdg > 0 ? "  ·  " + string.Format(CultureInfo.CurrentCulture, _loc["Cust.PendingCheques"], Numbers.Money(d.PendingChequesSdg)) : "");
        OverdueWarning = d.Overdue is { } o
            ? string.Format(CultureInfo.CurrentCulture, _loc["Cust.OverdueShort"], Numbers.Money(o.AmountSdg), o.Days) : null;
        OpenInvoices.Clear();
        foreach (var i in d.OpenInvoices) OpenInvoices.Add(i);
        var recent = await _api.SearchPaymentsAsync(new CustomerPaymentQuery { CustomerId = id, PageSize = 30 });
        Recent.Clear();
        foreach (var p in recent.Items) Recent.Add(p);
    }

    /// <summary>
    /// Puts everything the customer can pay now (balance − pending cheques) into the payment row whose method and currency were chosen
    /// (plan 12 §3b: no row is made as cash by itself).
    /// </summary>
    [RelayCommand]
    private void PayAll()
    {
        ErrorMessage = null;
        if (_max > 0 && !Payments.FillDue(_max)) ErrorMessage = _loc["Pay.ChooseMethodCurrency"];
    }

    /// <summary>Every payment row has its method and currency (plan 12 §3b).</summary>
    private bool CanSave() => Payments.IsComplete;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private Task SaveAsync()
    {
        StatusMessage = ErrorMessage = null;
        if (CustomerId is not { } customerId) return Task.CompletedTask;
        var parts = Payments.ToCustomerParts();
        if (parts.Count == 0)
        {
            ErrorMessage = _loc["Pay.NoAmount"];
            return Task.CompletedTask;
        }
        var question = string.Format(CultureInfo.CurrentCulture, _loc["Cust.ConfirmPayment"], Numbers.Money(Payments.TotalSdg), CustomerTitle);
        if (Payments.HasCheque) question += Environment.NewLine + _loc["Cust.ChequeLater"];
        if (!_dialogs.Confirm(question)) return Task.CompletedTask;
        var request = new CreateCustomerPaymentRequest(customerId, Notes, parts, _requestId);
        return RunAsync(async () =>
        {
            var payment = await _api.CreatePaymentAsync(request);
            _requestId = Guid.NewGuid();
            Payments.Clear();
            Notes = null;
            await LoadCustomerAsync();
            Selected = Recent.FirstOrDefault(p => p.Id == payment.Id);
            StatusMessage = string.Format(CultureInfo.CurrentCulture, _loc["Cust.PaymentSaved"], payment.PaymentNo, Numbers.Money(payment.AmountSdg));
            if (_dialogs.Confirm(string.Format(CultureInfo.CurrentCulture, _loc["Pay.AskPrint"], payment.PaymentNo)))
                await _printer.PrintAsync(() => _api.PrintPaymentAsync(payment.Id));
        }, _loc);
    }

    [RelayCommand]
    private Task PreviewAsync() => Selected is { } p ? _printer.PreviewAsync(() => _api.PreviewPaymentAsync(p.Id)) : Task.CompletedTask;

    [RelayCommand]
    private Task PrintAsync() => Selected is { } p ? _printer.PrintAsync(() => _api.PrintPaymentAsync(p.Id)) : Task.CompletedTask;

    [RelayCommand]
    private Task SavePdfAsync() => Selected is { } p ? _printer.SavePdfAsync(() => _api.PrintPaymentAsync(p.Id), p.PaymentNo) : Task.CompletedTask;
}
