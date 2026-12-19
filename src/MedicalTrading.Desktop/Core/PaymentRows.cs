using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MedicalTrading.Contracts.Customers;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Contracts.Suppliers;
using MedicalTrading.Contracts.Treasury;
using MedicalTrading.Desktop.Modules.Inventory;

namespace MedicalTrading.Desktop.Core;

/// <summary>Who gives the money: we pay a supplier (our cheques), or a customer pays us (the customer's cheques).</summary>
public enum PaymentSide { WePay, CustomerPays }

/// <summary>
/// One payment row: cash, a bank transfer, or a cheque (plan 11 §5, §5b). The method comes from the button that added the row. A transfer
/// or cheque waits for the user to choose the currency (plan 12 §3b); cash starts in the screen's cash currency (SDG, or the purchase
/// invoice's currency, R22) until the user changes it. Cash in USD goes to / comes from the USD cash box.
/// </summary>
public sealed partial class PaymentRowViewModel : ObservableObject
{
    public PaymentRowViewModel(PaymentSide side, PaymentMethodDto method, PaymentOptionsDto options)
    {
        Side = side;
        Method = method;
        AllAccounts = options.BankAccounts;
        Banks = options.Banks;
        if (IsCheque) ChequeDate = DateTime.Today;
    }

    public PaymentSide Side { get; }
    public PaymentMethodDto Method { get; }
    public bool IsCash => Method == PaymentMethodDto.Cash;
    public bool IsTransfer => Method == PaymentMethodDto.BankTransfer;
    public bool IsCheque => Method == PaymentMethodDto.Cheque;
    public bool IsBank => !IsCash;
    public bool IsCustomerCheque => IsCheque && Side == PaymentSide.CustomerPays;
    public bool IsOurCheque => IsCheque && Side == PaymentSide.WePay;
    public bool NeedsTransactionNo => IsCustomerCheque || (IsTransfer && Side == PaymentSide.CustomerPays);

    public IReadOnlyList<PosBankAccountDto> AllAccounts { get; }
    /// <summary>Only accounts in the chosen currency (none before it is chosen).</summary>
    public IReadOnlyList<PosBankAccountDto> Accounts => ChosenCurrency is { } c ? [.. AllAccounts.Where(a => a.Currency == c)] : [];
    public IReadOnlyList<PosBankDto> Banks { get; }
    public IReadOnlyList<CurrencyDto> Currencies { get; } = [CurrencyDto.Sdg, CurrencyDto.Usd];

    [ObservableProperty] public partial string? AmountText { get; set; }
    [ObservableProperty] public partial PosBankAccountDto? Account { get; set; }
    /// <summary>Empty until the user chooses it.</summary>
    [ObservableProperty] public partial CurrencyDto? ChosenCurrency { get; set; }
    [ObservableProperty] public partial PosBankDto? Bank { get; set; }
    [ObservableProperty] public partial string? ChequeNo { get; set; }
    [ObservableProperty] public partial string? TransactionNo { get; set; }
    [ObservableProperty] public partial DateTime? ChequeDate { get; set; }
    [ObservableProperty] public partial string? Notes { get; set; }

    public bool HasCurrency => ChosenCurrency is not null;

    private bool _settingDefault;

    /// <summary>True once the user chose this row's currency; a default no longer replaces it (R22).</summary>
    public bool CurrencyChosenByUser { get; private set; }

    /// <summary>Sets the currency as a default (not a user choice).</summary>
    public void SetDefaultCurrency(CurrencyDto currency)
    {
        _settingDefault = true;
        try
        {
            ChosenCurrency = currency;
        }
        finally
        {
            _settingDefault = false;
        }
    }

    partial void OnChosenCurrencyChanged(CurrencyDto? value)
    {
        if (!_settingDefault) CurrencyChosenByUser = true;
        OnPropertyChanged(nameof(Accounts));
        OnPropertyChanged(nameof(Currency));
        OnPropertyChanged(nameof(HasCurrency));
        if (Account is { } a && a.Currency != value) Account = null;
        // Our transfers and cheques, and a customer's transfer, need an account: suggest the first one of that currency. Where a
        // customer's cheque will be deposited may stay open.
        if (Account is null && IsBank && !IsCustomerCheque) Account = Accounts.FirstOrDefault();
    }

    public CurrencyDto Currency => ChosenCurrency ?? CurrencyDto.Sdg;

    public decimal Amount => HasCurrency && Numbers.TryParseDecimal(AmountText, out var a) && a > 0 ? decimal.Round(a, 2) : 0;

    public decimal AmountSdg(decimal? rate) => Currency == CurrencyDto.Sdg ? Amount : rate is > 0 ? decimal.Round(Amount * rate.Value, 2) : 0;

    public SupplierPaymentPartInput ToSupplierPart() => new(Method, Currency, Amount, IsCash ? null : Account?.Id, IsCheque ? ChequeNo : null,
        IsCheque ? InvTexts.ToDate(ChequeDate) : null, IsCash ? null : TransactionNo, Notes);

    public CustomerPaymentPartInput ToCustomerPart() => new(Method, Currency, Amount, IsCash ? null : Account?.Id, IsCheque ? Bank?.Id : null,
        IsCheque ? ChequeNo : null, IsCash ? null : TransactionNo, IsCheque ? InvTexts.ToDate(ChequeDate) : null, Notes);
}

/// <summary>The payment rows of a document, with the total in SDG at today's rate.</summary>
public sealed partial class PaymentRowsViewModel : ObservableObject
{
    private readonly LocalizationService _loc;

    public PaymentRowsViewModel(PaymentSide side, LocalizationService loc)
    {
        Side = side;
        _loc = loc;
        Rows.CollectionChanged += (_, _) => Changed();
    }

    public PaymentSide Side { get; }
    public ObservableCollection<PaymentRowViewModel> Rows { get; } = [];

    [ObservableProperty] public partial PaymentOptionsDto? Options { get; set; }
    [ObservableProperty] public partial string? TotalText { get; set; }

    /// <summary>
    /// The currency a new cash row starts in (R22): SDG, or on the purchase invoice the invoice's currency. Changing it moves the cash rows
    /// whose currency the user did not choose.
    /// </summary>
    [ObservableProperty] public partial CurrencyDto CashCurrency { get; set; } = CurrencyDto.Sdg;

    partial void OnCashCurrencyChanged(CurrencyDto value)
    {
        foreach (var row in Rows.Where(r => r.IsCash && !r.CurrencyChosenByUser)) row.SetDefaultCurrency(value);
    }

    /// <summary>Raised whenever an amount changes (the screen recomputes what is left).</summary>
    public event EventHandler? TotalChanged;

    /// <summary>
    /// A rate that replaces today's (from <see cref="Options"/>): money paid together with a purchase invoice is converted at the invoice's
    /// rate (plan 12 §4.3). Null = today's rate.
    /// </summary>
    [ObservableProperty] public partial decimal? FixedRate { get; set; }

    partial void OnFixedRateChanged(decimal? value) => Changed();

    public decimal? Rate => FixedRate is > 0 ? FixedRate : Options?.Rate;
    public decimal TotalSdg => Rows.Sum(r => r.AmountSdg(Rate));
    public bool HasCheque => Rows.Any(r => r.IsCheque);

    /// <summary>Adds a row: "Cash", "Transfer" or "Cheque".</summary>
    [RelayCommand]
    private void Add(string? kind)
    {
        if (Options is null) return;
        var method = kind switch
        {
            "Transfer" => PaymentMethodDto.BankTransfer,
            "Cheque" => PaymentMethodDto.Cheque,
            _ => PaymentMethodDto.Cash,
        };
        var row = new PaymentRowViewModel(Side, method, Options);
        if (row.IsCash) row.SetDefaultCurrency(CashCurrency);
        row.PropertyChanged += OnRowChanged;
        Rows.Add(row);
    }

    [RelayCommand]
    private void Remove(PaymentRowViewModel? row)
    {
        if (row is null) return;
        row.PropertyChanged -= OnRowChanged;
        Rows.Remove(row);
    }

    /// <summary>Every row has its method and currency (plan 12 §3b); until then the document cannot be saved.</summary>
    public bool IsComplete => Rows.All(r => r.HasCurrency);

    /// <summary>The tooltip of the disabled save button, or null.</summary>
    public string? IncompleteHint => IsComplete ? null : _loc["Pay.ChooseMethodCurrency"];

    /// <summary>
    /// The "pay all" buttons: the last row with a method and a currency gets what is still due (<paramref name="dueSdg"/> minus the other
    /// rows), in its currency. A USD amount is rounded down to the cent so it never pays more than is due. False when no row is ready.
    /// </summary>
    public bool FillDue(decimal dueSdg)
    {
        if (Rows.LastOrDefault(r => r.HasCurrency) is not { } row) return false;
        var rest = dueSdg - Rows.Where(r => r != row).Sum(r => r.AmountSdg(Rate));
        if (rest <= 0) row.AmountText = null;
        else if (row.Currency == CurrencyDto.Sdg) row.AmountText = rest.ToString("0.##", CultureInfo.InvariantCulture);
        else if (Rate is > 0)
            row.AmountText = decimal.Round(rest / Rate.Value, 2, MidpointRounding.ToZero).ToString("0.##", CultureInfo.InvariantCulture);
        return true;
    }

    public void Clear()
    {
        foreach (var r in Rows) r.PropertyChanged -= OnRowChanged;
        Rows.Clear();
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e) => Changed();

    private void Changed()
    {
        OnPropertyChanged(nameof(IsComplete));
        OnPropertyChanged(nameof(IncompleteHint));
        TotalText = Rows.Count == 0 ? null
            : string.Format(CultureInfo.CurrentCulture, _loc["Pay.Total"], Numbers.Money(TotalSdg))
              + (Rows.Any(r => r.Currency == CurrencyDto.Usd) && Rate is { } rate
                  ? "  ·  " + string.Format(CultureInfo.CurrentCulture, _loc["Pay.AtRate"], Numbers.Rate(rate)) : "");
        TotalChanged?.Invoke(this, EventArgs.Empty);
    }

    public IReadOnlyList<SupplierPaymentPartInput> ToSupplierParts() => [.. Rows.Where(r => r.Amount > 0).Select(r => r.ToSupplierPart())];

    public IReadOnlyList<CustomerPaymentPartInput> ToCustomerParts() => [.. Rows.Where(r => r.Amount > 0).Select(r => r.ToCustomerPart())];
}
