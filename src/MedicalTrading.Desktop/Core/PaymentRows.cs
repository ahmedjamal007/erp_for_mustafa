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

/// <summary>One payment row: cash (SDG), a bank transfer, or a cheque (plan 11 §5, §5b).</summary>
public sealed partial class PaymentRowViewModel : ObservableObject
{
    public PaymentRowViewModel(PaymentSide side, PaymentMethodDto method, PaymentOptionsDto options)
    {
        Side = side;
        Method = method;
        AllAccounts = options.BankAccounts;
        Banks = options.Banks;
        Account = method == PaymentMethodDto.Cash || IsCustomerCheque ? null : AllAccounts.FirstOrDefault(a => a.Currency == CurrencyDto.Sdg) ?? (AllAccounts.Count > 0 ? AllAccounts[0] : null);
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
    /// <summary>The currency is chosen only for a customer's cheque; otherwise cash is SDG and a bank row takes the account's currency.</summary>
    public bool CanChooseCurrency => IsCustomerCheque;
    public bool NeedsTransactionNo => IsCustomerCheque || (IsTransfer && Side == PaymentSide.CustomerPays);

    public IReadOnlyList<PosBankAccountDto> AllAccounts { get; }
    /// <summary>A customer's cheque may only be deposited into an account of its currency (P13).</summary>
    public IReadOnlyList<PosBankAccountDto> Accounts => IsCustomerCheque ? [.. AllAccounts.Where(a => a.Currency == ChequeCurrency)] : AllAccounts;
    public IReadOnlyList<PosBankDto> Banks { get; }
    public IReadOnlyList<CurrencyDto> Currencies { get; } = [CurrencyDto.Sdg, CurrencyDto.Usd];

    [ObservableProperty] public partial string? AmountText { get; set; }
    [ObservableProperty] public partial PosBankAccountDto? Account { get; set; }
    [ObservableProperty] public partial CurrencyDto ChequeCurrency { get; set; } = CurrencyDto.Sdg;
    [ObservableProperty] public partial PosBankDto? Bank { get; set; }
    [ObservableProperty] public partial string? ChequeNo { get; set; }
    [ObservableProperty] public partial string? TransactionNo { get; set; }
    [ObservableProperty] public partial DateTime? ChequeDate { get; set; }
    [ObservableProperty] public partial string? Notes { get; set; }

    partial void OnChequeCurrencyChanged(CurrencyDto value)
    {
        OnPropertyChanged(nameof(Accounts));
        OnPropertyChanged(nameof(Currency));
        if (Account is { } a && a.Currency != value) Account = null;
    }

    partial void OnAccountChanged(PosBankAccountDto? value) => OnPropertyChanged(nameof(Currency));

    public CurrencyDto Currency => IsCash ? CurrencyDto.Sdg : IsCustomerCheque ? ChequeCurrency : Account?.Currency ?? CurrencyDto.Sdg;

    public decimal Amount => Numbers.TryParseDecimal(AmountText, out var a) && a > 0 ? decimal.Round(a, 2) : 0;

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

    /// <summary>Raised whenever an amount changes (the screen recomputes what is left).</summary>
    public event EventHandler? TotalChanged;

    public decimal? Rate => Options?.Rate;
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

    /// <summary>One cash row with this amount (the "pay all" buttons).</summary>
    public void SetCash(decimal amount)
    {
        Clear();
        Add("Cash");
        Rows[0].AmountText = amount.ToString("0.##", CultureInfo.InvariantCulture);
    }

    public void Clear()
    {
        foreach (var r in Rows) r.PropertyChanged -= OnRowChanged;
        Rows.Clear();
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e) => Changed();

    private void Changed()
    {
        TotalText = Rows.Count == 0 ? null
            : string.Format(CultureInfo.CurrentCulture, _loc["Pay.Total"], Numbers.Money(TotalSdg))
              + (Rows.Any(r => r.Currency == CurrencyDto.Usd) && Rate is { } rate
                  ? "  ·  " + string.Format(CultureInfo.CurrentCulture, _loc["Pay.AtRate"], Numbers.Rate(rate)) : "");
        TotalChanged?.Invoke(this, EventArgs.Empty);
    }

    public IReadOnlyList<SupplierPaymentPartInput> ToSupplierParts() => [.. Rows.Where(r => r.Amount > 0).Select(r => r.ToSupplierPart())];

    public IReadOnlyList<CustomerPaymentPartInput> ToCustomerParts() => [.. Rows.Where(r => r.Amount > 0).Select(r => r.ToCustomerPart())];
}
