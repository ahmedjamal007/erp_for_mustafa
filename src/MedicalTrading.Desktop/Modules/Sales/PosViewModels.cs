using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using MedicalTrading.ApiClient;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.ApiClient.Http;
using MedicalTrading.Contracts.Customers;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Contracts.Treasury;
using MedicalTrading.Desktop.Core;
using MedicalTrading.Desktop.Modules.Customers;
using MedicalTrading.Desktop.Modules.Inventory;

namespace MedicalTrading.Desktop.Modules.Sales;

/// <summary>Stock of these products changed on the server (empty = all). Sent on the UI thread.</summary>
public sealed record StockChangedMessage(IReadOnlyList<long> ProductIds);

/// <summary>A tab of the Sales page.</summary>
public interface ISalesTab
{
    string Title { get; }
    Task LoadAsync();
}

/// <summary>Sales (plan 10 §6): the POS (one tab per open draft), pending invoices (plan 13) and the list of sales invoices.</summary>
public sealed partial class SalesPageViewModel : ObservableObject
{
    private readonly HashSet<ISalesTab> _loaded = [];
    private readonly PosViewModel _pos;
    private readonly PendingInvoicesViewModel _pending;
    private readonly ReturnsViewModel _returns;

    public SalesPageViewModel(AuthSession session, PosViewModel pos, PendingInvoicesViewModel pending, SalesInvoicesViewModel invoices,
        ReturnsViewModel returns)
    {
        _returns = returns;
        _pos = pos;
        _pending = pending;
        List<ISalesTab> tabs = [];
        if (session.Has(Permissions.Sales.Pos))
        {
            tabs.Add(pos);
            tabs.Add(pending);
        }
        tabs.Add(invoices);
        if (session.Has(Permissions.Sales.Returns)) tabs.Add(returns);
        Tabs = tabs;
        SelectedTab = tabs[0];
        pos.InvoiceConfirmed += (_, _) => invoices.MarkStale();
        returns.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ReturnsViewModel.StatusMessage)) invoices.MarkStale(); };
        pos.PendingChanged += (_, _) => { if (_loaded.Contains(pending)) _ = pending.LoadAsync(); };
        pending.OpenRequested += async (_, e) => await OpenInPosAsync(e.Draft, e.Confirm);
    }

    /// <summary>The Pending invoices tab, reloaded (from a notification or the sign-in reminder).</summary>
    public void ShowPending()
    {
        if (!Tabs.Contains(_pending)) return;
        if (SelectedTab == _pending) _ = _pending.LoadAsync();
        else SelectedTab = _pending;
        if (_loaded.Add(_pending)) _ = _pending.LoadAsync();
    }

    /// <summary>A pending invoice was taken: it becomes one of this user's POS tabs.</summary>
    private async Task OpenInPosAsync(DraftDto draft, bool confirm)
    {
        if (_loaded.Add(_pos)) await _pos.LoadAsync(); // loads the taken invoice with the other tabs
        SelectedTab = _pos;
        _pos.Show(draft, confirm);
    }

    /// <summary>Plan 14: the Returns tab opened on an invoice (from the invoice window's "Return" button).</summary>
    public async Task ShowReturnAsync(string invoiceNo)
    {
        if (!Tabs.Contains(_returns)) return;
        _loaded.Add(_returns);
        SelectedTab = _returns;
        await _returns.LoadAsync();
        await _returns.OpenInvoiceAsync(invoiceNo);
    }

    public static bool IsAvailableTo(AuthSession session) =>
        session.Has(Permissions.Sales.Pos) || session.Has(Permissions.Sales.ViewAll) || session.Has(Permissions.Sales.Returns);

    public IReadOnlyList<ISalesTab> Tabs { get; }

    [ObservableProperty]
    public partial ISalesTab? SelectedTab { get; set; }

    partial void OnSelectedTabChanged(ISalesTab? value)
    {
        if (value is null) return;
        if (_loaded.Add(value) || value is SalesInvoicesViewModel { IsStale: true }) _ = value.LoadAsync();
    }
}

/// <summary>The POS tab: the user's open drafts, each in its own tab, reopened at start-up (plan 10 P11b).</summary>
public sealed partial class PosViewModel : ViewModelBase, ISalesTab
{
    private readonly SalesApi api;
    private readonly LocalizationService loc;
    private readonly Dialogs dialogs;
    private readonly InvoicePrinter printer;
    private PosOptionsDto? _options;

    public PosViewModel(SalesApi api, LocalizationService loc, Dialogs dialogs, InvoicePrinter printer)
    {
        this.api = api;
        this.loc = loc;
        this.dialogs = dialogs;
        this.printer = printer;
        // Real-time stock (receipts, adjustments, sales on other PCs): open invoices re-read the products they contain.
        WeakReferenceMessenger.Default.Register<PosViewModel, StockChangedMessage>(this, static (r, m) =>
        {
            Serilog.Log.Information("POS: live stock change for products {Products}; {Drafts} open invoices re-check", m.ProductIds, r.Drafts.Count);
            foreach (var draft in r.Drafts.ToList()) _ = draft.RefreshStockAsync(m.ProductIds);
        });
    }

    public event EventHandler<SalesInvoiceDto>? InvoiceConfirmed;

    /// <summary>An invoice was saved as pending (the Pending tab reloads).</summary>
    public event EventHandler? PendingChanged;

    /// <summary>Shows this draft (taken from Pending invoices) as a tab; presses Confirm when asked.</summary>
    public void Show(DraftDto dto, bool confirm)
    {
        if (_options is null) return;
        var draft = Drafts.FirstOrDefault(d => d.Id == dto.Id) ?? Add(dto);
        SelectedDraft = draft;
        if (confirm && draft.ConfirmCommand.CanExecute(null)) draft.ConfirmCommand.Execute(null);
    }

    public string Title => loc["Pos.Tab"];

    public ObservableCollection<DraftViewModel> Drafts { get; } = [];

    [ObservableProperty] public partial DraftViewModel? SelectedDraft { get; set; }

    public Task LoadAsync() => RunAsync(async () =>
    {
        _options = await api.GetOptionsAsync();
        var mine = await api.GetDraftsAsync();
        foreach (var summary in mine)
            Add(await api.GetDraftAsync(summary.Id));
        if (Drafts.Count == 0) Add(await api.CreateDraftAsync());
        SelectedDraft = Drafts[0];
    }, loc);

    [RelayCommand]
    private Task NewDraftAsync() => RunAsync(async () =>
    {
        _options ??= await api.GetOptionsAsync();
        SelectedDraft = Add(await api.CreateDraftAsync());
    }, loc);

    [RelayCommand]
    private async Task CloseDraftAsync(DraftViewModel? draft)
    {
        Serilog.Log.Information("POS: close draft {Draft} clicked (busy {Busy})", draft?.Id, IsBusy);
        if (draft is null) return;
        await RunAsync(async () =>
        {
            if (draft.Lines.Count > 0 || draft.Payments.Count > 0)
            {
                if (!dialogs.Confirm(string.Format(CultureInfo.CurrentCulture, loc["Pos.ConfirmDeleteDraft"], draft.Header))) return;
            }
            await draft.StopAsync();
            await api.DeleteDraftAsync(draft.Id);
            Remove(draft);
            Serilog.Log.Information("POS: draft {Draft} deleted", draft.Id);
        }, loc);
    }

    private DraftViewModel Add(DraftDto dto)
    {
        var draft = new DraftViewModel(api, loc, dialogs, _options!, dto);
        draft.Confirmed += async (_, invoice) =>
        {
            Remove(draft);
            InvoiceConfirmed?.Invoke(this, invoice);
            await printer.ShowInvoiceAsync(invoice.Id, justConfirmed: true);
        };
        draft.SavedAsPending += (_, _) =>
        {
            Remove(draft);
            PendingChanged?.Invoke(this, EventArgs.Empty);
        };
        Drafts.Add(draft);
        return draft;
    }

    private void Remove(DraftViewModel draft)
    {
        var index = Drafts.IndexOf(draft);
        Drafts.Remove(draft);
        draft.Dispose();
        if (Drafts.Count == 0) _ = ReplaceLastDraftAsync();
        else SelectedDraft = Drafts[Math.Clamp(index, 0, Drafts.Count - 1)];
    }

    /// <summary>There is always one open invoice to type into (called while another command may still be busy).</summary>
    private async Task ReplaceLastDraftAsync()
    {
        try { SelectedDraft = Add(await api.CreateDraftAsync()); }
        catch (ApiConnectionException ex) { ErrorMessage = string.Format(CultureInfo.CurrentCulture, loc["Error.Connection"], ex.Server); }
        catch (ApiException ex) { ErrorMessage = ex.Message; }
    }
}

/// <summary>A product in the search dropdown.</summary>
public sealed record ProductSuggestion(PosProductDto Product, string PriceText, string StockText)
{
    public string Name => Product.NameAr;
    public string Detail => string.Join("  ·  ", new[] { Product.Code, Product.Barcode, Product.NameEn }.Where(x => !string.IsNullOrEmpty(x)));
}

/// <summary>A choice in a line's batch list; <see cref="Id"/> null = automatic (earliest expiry, plan 10 B1).</summary>
public sealed record BatchOption(long? Id, string Text, ExpiryStateDto State);

/// <summary>A warning under the invoice; <see cref="Blocking"/> ones must be fixed before confirming.</summary>
public sealed record WarningRow(string Text, bool Blocking);

/// <summary>One invoice line being edited.</summary>
public sealed partial class PosLineViewModel : ObservableObject
{
    private readonly LocalizationService _loc;

    public PosLineViewModel(LocalizationService loc, long productId, string code, string name, decimal listPrice, int available)
    {
        _loc = loc;
        ProductId = productId;
        Code = code;
        Name = name;
        ListPrice = listPrice;
        Available = available;
        PriceText = Numbers.Money(listPrice);
        Batches.Add(new BatchOption(null, loc["Pos.BatchAuto"], ExpiryStateDto.Ok));
        SelectedBatch = Batches[0];
    }

    public long ProductId { get; }
    public string Code { get; }
    public string Name { get; }
    public decimal ListPrice { get; }
    /// <summary>Sellable pieces now (batches with stock, not expired); updated live when the stock changes.</summary>
    [ObservableProperty] public partial int Available { get; set; }

    /// <summary>Pieces in expired batches (sold only if the cashier picks that batch).</summary>
    [ObservableProperty] public partial int Expired { get; set; }

    public string AvailableText => StockText(_loc, Available, Expired);

    /// <summary>"In stock: 0 · expired: 100".</summary>
    public static string StockText(LocalizationService loc, int available, int expired) =>
        string.Format(CultureInfo.CurrentCulture, loc["Pos.InStock"], available)
        + (expired > 0 ? string.Format(CultureInfo.CurrentCulture, loc["Pos.ExpiredStock"], expired) : "");

    partial void OnAvailableChanged(int value) => OnPropertyChanged(nameof(AvailableText));

    partial void OnExpiredChanged(int value) => OnPropertyChanged(nameof(AvailableText));

    public ObservableCollection<BatchOption> Batches { get; } = [];

    [ObservableProperty] public partial BatchOption? SelectedBatch { get; set; }
    [ObservableProperty] public partial string? QuantityText { get; set; } = "1";
    [ObservableProperty] public partial string? BonusText { get; set; } = "0";
    [ObservableProperty] public partial string? PriceText { get; set; }
    [ObservableProperty] public partial string? TotalText { get; set; }
    /// <summary>The batches the server will use (e.g. "B-12 (2027-03) × 5").</summary>
    [ObservableProperty] public partial string? AllocationText { get; set; }
    [ObservableProperty] public partial bool HasProblem { get; set; }

    public int Quantity => int.TryParse(QuantityText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var q) && q >= 0 ? q : 0;
    public int Bonus => int.TryParse(BonusText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var b) && b >= 0 ? b : 0;
    public decimal Price => Numbers.TryParseDecimal(PriceText, out var p) && p >= 0 ? SalesMath.Round(p) : ListPrice;
    public bool PriceOverridden => Price != ListPrice;

    /// <summary>Fills (or refreshes) the batch list, keeping the automatic choice first.</summary>
    public void SetBatches(IEnumerable<PosBatchDto> batches, long? selected)
    {
        var automatic = Batches[0];
        Batches.Clear();
        Batches.Add(automatic);
        foreach (var b in batches)
            Batches.Add(new BatchOption(b.Id,
                $"{InvTexts.Batch(b.BatchNo)}  ({InvTexts.ExpiryText(b.ExpiryDate)})  × {b.QuantityOnHand.ToString(CultureInfo.InvariantCulture)}"
                + (b.ExpiryState == ExpiryStateDto.Ok ? "" : "  " + InvTexts.Expiry(b.ExpiryState, _loc)), b.ExpiryState));
        SelectedBatch = Batches.FirstOrDefault(o => o.Id == selected) ?? Batches[0];
    }

    public DraftLineInput ToInput() => new(ProductId, SelectedBatch?.Id, Quantity, Bonus, Price, PriceOverridden);
}

/// <summary>One payment being edited (cash, bank transfer or cheque).</summary>
public sealed partial class PosPaymentViewModel : ObservableObject
{
    /// <param name="currency">Null for a new row: the cashier chooses it after the method (plan 12 §3b).</param>
    public PosPaymentViewModel(PaymentMethodDto method, CurrencyDto? currency, IReadOnlyList<PosBankAccountDto> accounts, IReadOnlyList<PosBankDto> banks)
    {
        Method = method;
        AllAccounts = accounts;
        Banks = banks;
        Currency = currency;
    }

    public PaymentMethodDto Method { get; }
    public bool IsCash => Method == PaymentMethodDto.Cash;
    public bool IsTransfer => Method == PaymentMethodDto.BankTransfer;
    public bool IsCheque => Method == PaymentMethodDto.Cheque;
    public bool IsBank => !IsCash;

    public IReadOnlyList<PosBankAccountDto> AllAccounts { get; }
    /// <summary>Only accounts in the chosen currency (S1, plan 12 §3b); none before it is chosen.</summary>
    public IReadOnlyList<PosBankAccountDto> Accounts => Currency is { } c ? [.. AllAccounts.Where(a => a.Currency == c)] : [];
    public IReadOnlyList<PosBankDto> Banks { get; }
    public IReadOnlyList<CurrencyDto> Currencies { get; } = [CurrencyDto.Sdg, CurrencyDto.Usd];

    /// <summary>Empty until the cashier chooses it.</summary>
    [ObservableProperty] public partial CurrencyDto? Currency { get; set; }
    [ObservableProperty] public partial string? AmountText { get; set; }
    [ObservableProperty] public partial PosBankAccountDto? Account { get; set; }
    [ObservableProperty] public partial PosBankDto? Bank { get; set; }
    [ObservableProperty] public partial string? ChequeNo { get; set; }
    [ObservableProperty] public partial string? TransactionNo { get; set; }
    [ObservableProperty] public partial DateTime? ChequeDate { get; set; }
    [ObservableProperty] public partial string? Notes { get; set; }
    /// <summary>Something is missing or wrong in this payment (shown only after Confirm was pressed).</summary>
    [ObservableProperty] public partial bool HasError { get; set; }

    public bool HasCurrency => Currency is not null;

    partial void OnCurrencyChanged(CurrencyDto? value)
    {
        OnPropertyChanged(nameof(Accounts));
        OnPropertyChanged(nameof(HasCurrency));
        if (Account is { } a && a.Currency != value) Account = null;
        if (IsTransfer && Account is null) Account = Accounts.FirstOrDefault();
    }

    public decimal Amount => HasCurrency && Numbers.TryParseDecimal(AmountText, out var a) && a > 0 ? SalesMath.Round(a) : 0;

    /// <summary>Only for a row whose currency was chosen (the others are not sent yet).</summary>
    public DraftPaymentInput ToInput() => new(Method, Currency ?? CurrencyDto.Sdg, Amount, IsCash ? null : Account?.Id, IsCheque ? Bank?.Id : null,
        IsCheque ? ChequeNo : null, IsCash ? null : TransactionNo, IsCheque ? InvTexts.ToDate(ChequeDate) : null, Notes);
}

/// <summary>
/// One open invoice (a draft, plan 10 P11): customer, items, discount, payments, live totals and warnings. Every change is saved to the
/// server about a second after typing stops, so nothing is lost if the PC restarts; the server re-checks everything on Confirm.
/// </summary>
public sealed partial class DraftViewModel : ViewModelBase, IDisposable
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(1);

    private readonly SalesApi _api;
    private readonly LocalizationService _loc;
    private readonly Dialogs _dialogs;
    private readonly PosOptionsDto _options;
    private readonly SemaphoreSlim _saving = new(1, 1);
    private CancellationTokenSource? _saveDelay;
    private CancellationTokenSource? _customerTyping;
    private CancellationTokenSource? _productTyping;
    private bool _loading;
    private bool _dirty;
    private bool _settingText;
    private string? _suggestedFor;
    private int _version;
    private IReadOnlyList<DraftWarningDto> _serverWarnings = [];
    /// <summary>
    /// False until the user presses Confirm: missing customer, items or payment details are not shown while the invoice is being typed
    /// (plan 12 §1). After the first Confirm they are shown and updated live as the user fixes them.
    /// </summary>
    private bool _showInputErrors;

    public DraftViewModel(SalesApi api, LocalizationService loc, Dialogs dialogs, PosOptionsDto options, DraftDto draft)
    {
        _api = api;
        _loc = loc;
        _dialogs = dialogs;
        _options = options;
        Id = draft.Id;
        Load(draft);
    }

    public event EventHandler<SalesInvoiceDto>? Confirmed;

    /// <summary>"Save invoice" (plan 13): the invoice now waits in Pending invoices; its tab closes.</summary>
    public event EventHandler? SavedAsPending;

    public long Id { get; }

    public string Header => Customer is { } c ? c.Name : string.Format(CultureInfo.CurrentCulture, _loc["Pos.NewInvoice"], Id);

    public ObservableCollection<CustomerSuggestion> CustomerSuggestions { get; } = [];
    public ObservableCollection<ProductSuggestion> ProductSuggestions { get; } = [];
    public ObservableCollection<PosLineViewModel> Lines { get; } = [];
    public ObservableCollection<PosPaymentViewModel> Payments { get; } = [];
    public ObservableCollection<WarningRow> Warnings { get; } = [];
    public IReadOnlyList<DiscountTypeDto> DiscountTypes { get; } = [DiscountTypeDto.None, DiscountTypeDto.Amount, DiscountTypeDto.Percent];

    public bool CanChangePrice => _options.CanChangePrice;
    public bool PriceLocked => !_options.CanChangePrice;
    public bool CanGiveBonus => _options.CanGiveBonus;
    public bool CanDiscount => _options.MaxDiscountPercent > 0;
    public string RateText => _options.Rate is { } r ? string.Format(CultureInfo.CurrentCulture, _loc["Pos.Rate"], Numbers.Rate(r)) : _loc["Pos.NoRate"];

    // ---- customer
    [ObservableProperty] public partial string? CustomerSearchText { get; set; }
    [ObservableProperty] public partial bool IsCustomerListOpen { get; set; }
    [ObservableProperty] public partial CustomerSuggestion? HighlightedCustomer { get; set; }
    [ObservableProperty] public partial CustomerLookupDto? Customer { get; set; }
    [ObservableProperty] public partial string? CustomerInfo { get; set; }
    [ObservableProperty] public partial string? OverdueBadge { get; set; }

    // ---- products
    [ObservableProperty] public partial string? ProductSearchText { get; set; }
    [ObservableProperty] public partial bool IsProductListOpen { get; set; }
    [ObservableProperty] public partial ProductSuggestion? HighlightedProduct { get; set; }
    [ObservableProperty] public partial PosLineViewModel? SelectedLine { get; set; }
    [ObservableProperty] public partial string? ProductMessage { get; set; }

    // ---- discount, notes
    [ObservableProperty] public partial DiscountTypeDto DiscountType { get; set; }
    [ObservableProperty] public partial string? DiscountText { get; set; }
    [ObservableProperty] public partial string? Notes { get; set; }

    // ---- totals
    [ObservableProperty] public partial string? SubtotalText { get; set; }
    [ObservableProperty] public partial string? DiscountAmountText { get; set; }
    [ObservableProperty] public partial string? NetText { get; set; }
    [ObservableProperty] public partial string? NetUsdText { get; set; }
    [ObservableProperty] public partial string? PaidText { get; set; }
    [ObservableProperty] public partial string? RemainingText { get; set; }
    [ObservableProperty] public partial string? ChangeText { get; set; }
    [ObservableProperty] public partial string? AmountInWords { get; set; }
    [ObservableProperty] public partial string? SaveState { get; set; }
    [ObservableProperty] public partial bool HasBlocking { get; set; }
    /// <summary>Confirm was pressed without a customer: the customer box is outlined in red.</summary>
    [ObservableProperty] public partial bool CustomerMissing { get; set; }
    /// <summary>Confirm was pressed without items: the product search is outlined in red.</summary>
    [ObservableProperty] public partial bool LinesMissing { get; set; }

    public decimal RemainingSdg { get; private set; }

    // ================================================================ customer

    partial void OnCustomerSearchTextChanged(string? value)
    {
        if (_settingText) return;
        _customerTyping?.Cancel();
        _customerTyping = new CancellationTokenSource();
        _ = SuggestCustomersAsync(value, _customerTyping.Token);
    }

    private async Task SuggestCustomersAsync(string? text, CancellationToken ct)
    {
        try
        {
            await Task.Delay(250, ct);
            CustomerSuggestions.Clear();
            if (!string.IsNullOrWhiteSpace(text))
                foreach (var c in await _api.LookupCustomersAsync(text, ct))
                    CustomerSuggestions.Add(new CustomerSuggestion(c,
                        c.Overdue is { } o ? string.Format(CultureInfo.CurrentCulture, _loc["Cust.OverdueBadge"], o.Days) : null,
                        Numbers.Money(c.BalanceSdg)));
            if (ct.IsCancellationRequested) return;
            HighlightedCustomer = CustomerSuggestions.FirstOrDefault();
            IsCustomerListOpen = CustomerSuggestions.Count > 0;
        }
        catch (OperationCanceledException) { /* still typing */ }
        catch (ApiConnectionException ex) { ErrorMessage = string.Format(CultureInfo.CurrentCulture, _loc["Error.Connection"], ex.Server); }
        catch (ApiException ex) { ErrorMessage = ex.Message; }
    }

    public void ChooseCustomer(CustomerSuggestion? suggestion)
    {
        if ((suggestion ?? HighlightedCustomer) is not { } chosen) return;
        IsCustomerListOpen = false;
        _customerTyping?.Cancel();
        SetCustomer(chosen.Customer);
        Changed();
    }

    public void MoveCustomerHighlight(int step) => HighlightedCustomer = Move(CustomerSuggestions, HighlightedCustomer, step);

    public void CloseLists() => IsCustomerListOpen = IsProductListOpen = false;

    [RelayCommand]
    private void UseCashCustomer()
    {
        SetCustomer(_options.CashCustomer);
        Changed();
    }

    private void SetCustomer(CustomerLookupDto? customer)
    {
        Customer = customer;
        _settingText = true;
        try { CustomerSearchText = customer?.Name; }
        finally { _settingText = false; }
        CustomerInfo = customer is null ? null
            : $"{customer.Code}  ·  {customer.Mobile}  ·  {string.Format(CultureInfo.CurrentCulture, _loc["Pos.CustomerBalance"], Numbers.Money(customer.BalanceSdg))}";
        OverdueBadge = customer?.Overdue is { } o
            ? string.Format(CultureInfo.CurrentCulture, _loc["Pos.OverdueBadge"], Numbers.Money(o.AmountSdg), o.Days)
            : null;
        OnPropertyChanged(nameof(Header));
    }

    // ================================================================ products

    partial void OnProductSearchTextChanged(string? value)
    {
        if (_settingText) return;
        _productTyping?.Cancel();
        _productTyping = new CancellationTokenSource();
        _ = SuggestProductsAsync(value, _productTyping.Token);
    }

    private async Task SuggestProductsAsync(string? text, CancellationToken ct)
    {
        try
        {
            await Task.Delay(250, ct);
            var rows = string.IsNullOrWhiteSpace(text) ? [] : await _api.SearchProductsAsync(text, ct);
            if (ct.IsCancellationRequested) return;
            ShowProducts(rows, text?.Trim());
        }
        catch (OperationCanceledException) { /* still typing */ }
        catch (ApiConnectionException ex) { ErrorMessage = string.Format(CultureInfo.CurrentCulture, _loc["Error.Connection"], ex.Server); }
        catch (ApiException ex) { ErrorMessage = ex.Message; }
    }

    private void ShowProducts(IReadOnlyList<PosProductDto> rows, string? text)
    {
        _suggestedFor = text;
        ProductSuggestions.Clear();
        foreach (var p in rows)
            ProductSuggestions.Add(new ProductSuggestion(p, Numbers.Money(p.RetailPriceSdg),
                PosLineViewModel.StockText(_loc, p.AvailableQty, p.ExpiredQty)));
        HighlightedProduct = ProductSuggestions.FirstOrDefault();
        IsProductListOpen = ProductSuggestions.Count > 0;
        ProductMessage = rows.Count == 0 && !string.IsNullOrWhiteSpace(ProductSearchText) ? _loc["Pos.NoProduct"] : null;
    }

    /// <summary>
    /// Enter in the product box: a scanned barcode (or exact code) adds the product at once; otherwise the highlighted suggestion is added.
    /// </summary>
    public async Task AddFromSearchAsync()
    {
        var text = ProductSearchText?.Trim();
        if (string.IsNullOrEmpty(text)) return;
        _productTyping?.Cancel();
        try
        {
            // A scanner types the barcode and Enter faster than the suggestions update: ask the server for this exact text.
            var listShowsThisText = IsProductListOpen && _suggestedFor == text;
            var rows = await _api.SearchProductsAsync(text);
            var exact = rows.FirstOrDefault(p => p.Barcode == text || string.Equals(p.Code, text, StringComparison.OrdinalIgnoreCase));
            if (exact is not null) await AddProductAsync(exact);
            else if (listShowsThisText && HighlightedProduct is { } highlighted) await AddProductAsync(highlighted.Product);
            else if (rows.Count == 1) await AddProductAsync(rows[0]);
            else ShowProducts(rows, text);
        }
        catch (ApiConnectionException ex) { ErrorMessage = string.Format(CultureInfo.CurrentCulture, _loc["Error.Connection"], ex.Server); }
        catch (ApiException ex) { ErrorMessage = ex.Message; }
    }

    public void MoveProductHighlight(int step) => HighlightedProduct = Move(ProductSuggestions, HighlightedProduct, step);

    public Task ChooseProductAsync(ProductSuggestion? suggestion) =>
        (suggestion ?? HighlightedProduct) is { } chosen ? AddProductAsync(chosen.Product) : Task.CompletedTask;

    /// <summary>Adds the product, or one more piece when the same product (automatic batch) is already the last line.</summary>
    private async Task AddProductAsync(PosProductDto product)
    {
        IsProductListOpen = false;
        _settingText = true;
        try { ProductSearchText = ""; }
        finally { _settingText = false; }
        ProductMessage = product.AvailableQty > 0 ? null
            : product.ExpiredQty > 0 ? string.Format(CultureInfo.CurrentCulture, _loc["Pos.OnlyExpired"], product.NameAr, product.ExpiredQty)
            : string.Format(CultureInfo.CurrentCulture, _loc["Pos.OutOfStock"], product.NameAr);

        var existing = Lines.LastOrDefault(l => l.ProductId == product.Id && l.SelectedBatch?.Id is null);
        if (existing is not null)
        {
            existing.QuantityText = (existing.Quantity + 1).ToString(CultureInfo.InvariantCulture);
            SelectedLine = existing;
            return;
        }
        var line = NewLine(product.Id, product.Code, product.NameAr, product.RetailPriceSdg, product.AvailableQty);
        line.Expired = product.ExpiredQty;
        Lines.Add(line);
        SelectedLine = line;
        Changed();
        try { line.SetBatches(await _api.GetBatchesAsync(product.Id), null); }
        catch (ApiException) { /* the automatic batch still works */ }
        catch (ApiConnectionException) { /* idem */ }
    }

    private PosLineViewModel NewLine(long productId, string code, string name, decimal listPrice, int available)
    {
        var line = new PosLineViewModel(_loc, productId, code, name, listPrice, available);
        line.PropertyChanged += OnLineChanged;
        return line;
    }

    private void OnLineChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PosLineViewModel.QuantityText) or nameof(PosLineViewModel.BonusText) or nameof(PosLineViewModel.PriceText)
            or nameof(PosLineViewModel.SelectedBatch))
            Changed();
    }

    [RelayCommand]
    private void RemoveLine(PosLineViewModel? line)
    {
        if ((line ?? SelectedLine) is not { } l) return;
        l.PropertyChanged -= OnLineChanged;
        Lines.Remove(l);
        Changed();
    }

    // ================================================================ payments

    /// <summary>
    /// Adds a payment of this method ("Cash", "Transfer" or "Cheque"). Cash starts in SDG (R22); for a transfer or cheque the cashier
    /// chooses the currency (plan 12 §3b). Once the currency is set, the amount still due is suggested in it.
    /// </summary>
    [RelayCommand]
    private void AddPayment(string? kind)
    {
        var method = kind switch
        {
            "Transfer" => PaymentMethodDto.BankTransfer,
            "Cheque" => PaymentMethodDto.Cheque,
            _ => PaymentMethodDto.Cash,
        };
        var payment = NewPayment(method, null);
        if (method == PaymentMethodDto.Cheque) payment.ChequeDate = DateTime.Today;
        Payments.Add(payment);
        if (method == PaymentMethodDto.Cash) payment.Currency = CurrencyDto.Sdg; // R22 (suggests what is still due)
        Changed();
    }

    private PosPaymentViewModel NewPayment(PaymentMethodDto method, CurrencyDto? currency)
    {
        var payment = new PosPaymentViewModel(method, currency, _options.BankAccounts, _options.Banks);
        payment.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PosPaymentViewModel.Currency) && !_loading) CurrencyChosen(payment);
            if (e.PropertyName is not (nameof(PosPaymentViewModel.Accounts) or nameof(PosPaymentViewModel.HasCurrency))) Changed();
        };
        return payment;
    }

    /// <summary>The cashier chose the currency: suggest what is still due in it, and the usual deposit account for a cheque.</summary>
    private void CurrencyChosen(PosPaymentViewModel payment)
    {
        if (payment.Currency is not { } currency) return;
        if (payment.IsCheque && payment.Account is null)
            payment.Account = payment.Accounts.FirstOrDefault(a => a.Id == _options.DefaultDepositAccountId);
        if (!string.IsNullOrWhiteSpace(payment.AmountText)) return;
        var others = SalesMath.Compute(Lines.Select(l => (l.Quantity, l.Price)), DiscountType, DiscountValue,
            ReadyPayments.Where(p => p != payment).Select(p => (p.Method, p.Currency!.Value, p.Amount)), _options.Rate);
        if (others.RemainingSdg <= 0) return;
        payment.AmountText = currency == CurrencyDto.Usd
            ? (_options.Rate is > 0 ? SalesMath.ToUsd(others.RemainingSdg, _options.Rate).ToString("0.##", CultureInfo.InvariantCulture) : null)
            : others.RemainingSdg.ToString("0.##", CultureInfo.InvariantCulture);
    }

    /// <summary>The payments whose currency was chosen: only these count and are saved.</summary>
    private IEnumerable<PosPaymentViewModel> ReadyPayments => Payments.Where(p => p.HasCurrency);

    /// <summary>Every payment has its method and currency (plan 12 §3b); until then Confirm stays disabled.</summary>
    public bool PaymentsComplete => Payments.All(p => p.HasCurrency);

    /// <summary>The Confirm button's tooltip: the shortcut, or why it is disabled.</summary>
    public string ConfirmToolTip => PaymentsComplete ? "F9" : _loc["Pay.ChooseMethodCurrency"];

    /// <summary>The "Save invoice" button's tooltip: what it does, or why it is disabled.</summary>
    public string SavePendingToolTip => PaymentsComplete ? _loc["Pos.SavePendingHint"] : _loc["Pay.ChooseMethodCurrency"];

    [RelayCommand]
    private void RemovePayment(PosPaymentViewModel? payment)
    {
        if (payment is null) return;
        Payments.Remove(payment);
        Changed();
    }

    public bool HasDiscount => DiscountType != DiscountTypeDto.None;

    partial void OnDiscountTypeChanged(DiscountTypeDto value)
    {
        OnPropertyChanged(nameof(HasDiscount));
        Changed();
    }
    partial void OnDiscountTextChanged(string? value) => Changed();
    partial void OnNotesChanged(string? value) => Changed();

    // ================================================================ totals, saving

    private decimal DiscountValue => DiscountType == DiscountTypeDto.None ? 0
        : Numbers.TryParseDecimal(DiscountText, out var d) && d >= 0 ? d : 0;

    /// <summary>Something changed: totals at once (same arithmetic as the server), save shortly after.</summary>
    private void Changed()
    {
        OnPropertyChanged(nameof(PaymentsComplete));
        OnPropertyChanged(nameof(ConfirmToolTip));
        OnPropertyChanged(nameof(SavePendingToolTip));
        ConfirmCommand.NotifyCanExecuteChanged();
        SavePendingCommand.NotifyCanExecuteChanged();
        if (_loading) return;
        Recalculate();
        _dirty = true;
        SaveState = _loc["Pos.Unsaved"];
        _saveDelay?.Cancel();
        _saveDelay = new CancellationTokenSource();
        _ = SaveLaterAsync(_saveDelay.Token);
    }

    private void Recalculate()
    {
        foreach (var l in Lines) l.TotalText = Numbers.Money(SalesMath.LineTotal(l.Quantity, l.Price));
        var t = SalesMath.Compute(Lines.Select(l => (l.Quantity, l.Price)), DiscountType, DiscountValue,
            ReadyPayments.Select(p => (p.Method, p.Currency!.Value, p.Amount)), _options.Rate);
        SubtotalText = Numbers.Money(t.SubtotalSdg);
        DiscountAmountText = t.DiscountSdg > 0 ? "- " + Numbers.Money(t.DiscountSdg) : "0";
        NetText = Numbers.Money(t.NetSdg);
        NetUsdText = "$ " + Numbers.Money(t.NetUsd);
        PaidText = Numbers.Money(t.CountedPaidSdg);
        RemainingSdg = t.RemainingSdg;
        RemainingText = Numbers.Money(t.RemainingSdg);
        ChangeText = t.ChangeSdg > 0 ? Numbers.Money(t.ChangeSdg) : null;
        AmountInWords = ArabicAmountInWords.Sdg(t.NetSdg);

        // Warnings the desktop can tell at once (the server's list replaces them after each save).
        var local = new List<WarningRow>();
        if (t.DiscountSdg > 0 && t.DiscountPercent > _options.MaxDiscountPercent + 0.0001m)
            local.Add(new WarningRow(string.Format(CultureInfo.CurrentCulture, _loc["Pos.Warn.DiscountTooHigh"],
                t.DiscountPercent.ToString("0.##", CultureInfo.InvariantCulture), _options.MaxDiscountPercent.ToString("0.##", CultureInfo.InvariantCulture)), true));
        if (t.ExcessNonCashSdg > 0)
            local.Add(new WarningRow(string.Format(CultureInfo.CurrentCulture, _loc["Pos.Warn.ExcessNonCash"], Numbers.Money(t.ExcessNonCashSdg)), true));
        ShowWarnings(local);
    }

    private void ShowWarnings(List<WarningRow> local)
    {
        Warnings.Clear();
        foreach (var w in local) Warnings.Add(w);
        var badPayments = new HashSet<int>();
        var customerMissing = false;
        var linesMissing = false;
        foreach (var w in _serverWarnings)
        {
            if (w.Code is "DiscountTooHigh" or "ExcessNonCash") continue; // shown live above
            if (DraftWarningCodes.IsInput(w.Code))
            {
                if (!_showInputErrors) continue;
                customerMissing |= w.Code == DraftWarningCodes.NoCustomer;
                linesMissing |= w.Code == DraftWarningCodes.NoLines;
                if (DraftWarningCodes.PaymentInput.Contains(w.Code) && w.Args is [var no, ..]
                    && int.TryParse(no, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
                    badPayments.Add(n);
            }
            Warnings.Add(new WarningRow(Text(w), w.Blocking));
        }
        HasBlocking = Warnings.Any(w => w.Blocking);
        CustomerMissing = customerMissing;
        LinesMissing = linesMissing;
        // The server numbers the payments in the order they are sent (only those with a currency), 1 = first.
        var sent = 0;
        foreach (var p in Payments) p.HasError = p.HasCurrency && badPayments.Contains(++sent);
    }

    private string Text(DraftWarningDto w)
    {
        if (string.IsNullOrEmpty(w.Code) || System.Windows.Application.Current?.TryFindResource("Pos.Warn." + w.Code) is not string format)
            return w.Message;
        try { return string.Format(CultureInfo.CurrentCulture, format, [.. (w.Args ?? []).Cast<object>()]); }
        catch (FormatException) { return w.Message; }
    }

    private async Task SaveLaterAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(SaveDelay, ct);
            await SaveAsync();
        }
        catch (OperationCanceledException) { /* more typing */ }
    }

    /// <summary>Saves the draft now (one save at a time); the server answers with its checks.</summary>
    private async Task<bool> SaveAsync()
    {
        await _saving.WaitAsync();
        try
        {
            if (!_dirty) return true;
            _dirty = false;
            SaveState = _loc["Pos.Saving"];
            var request = new SaveDraftRequest(Customer?.Id, DiscountType, DiscountValue, Notes,
                [.. Lines.Where(l => l.Quantity + l.Bonus > 0).Select(l => l.ToInput())], [.. ReadyPayments.Select(p => p.ToInput())], _version);
            var saved = await _api.SaveDraftAsync(Id, request);
            _version = saved.Version;
            ApplyServer(saved);
            SaveState = _dirty ? _loc["Pos.Unsaved"] : _loc["Pos.Saved"];
            ErrorMessage = null;
            return true;
        }
        catch (ApiConnectionException ex)
        {
            _dirty = true;
            SaveState = _loc["Pos.Unsaved"];
            ErrorMessage = string.Format(CultureInfo.CurrentCulture, _loc["Error.Connection"], ex.Server);
            return false;
        }
        catch (ApiException ex) when (ex.IsConflict)
        {
            // Changed in another window: take the server's copy.
            var fresh = await _api.GetDraftAsync(Id);
            Load(fresh);
            ErrorMessage = _loc["Pos.ReloadedDraft"];
            return false;
        }
        catch (ApiException ex)
        {
            _dirty = true;
            SaveState = _loc["Pos.Unsaved"];
            ErrorMessage = ex.Message;
            return false;
        }
        finally
        {
            _saving.Release();
        }
    }

    /// <summary>
    /// The stock of some products changed on the server: re-read this invoice's stock check (shortages, batches, warnings) and the
    /// open product list. Unsaved typing is never overwritten: a pending save re-checks everything anyway.
    /// </summary>
    public async Task RefreshStockAsync(IReadOnlyList<long> productIds)
    {
        bool Affects(long productId) => productIds.Count == 0 || productIds.Contains(productId);
        try
        {
            if (IsProductListOpen && ProductSuggestions.Any(p => Affects(p.Product.Id)) && !string.IsNullOrWhiteSpace(_suggestedFor))
                ShowProducts(await _api.SearchProductsAsync(_suggestedFor), _suggestedFor);
            if (ProductMessage is not null) ProductMessage = null;

            var lines = Lines.Where(l => Affects(l.ProductId)).ToList();
            if (lines.Count == 0) return;
            foreach (var line in lines) _ = LoadBatchesAsync(line, line.SelectedBatch?.Id);
            if (_dirty) return;
            await _saving.WaitAsync();
            try
            {
                if (_dirty) return;
                var fresh = await _api.GetDraftAsync(Id);
                if (fresh.Version == _version && fresh.ConfirmedInvoiceId is null) ApplyServer(fresh);
            }
            finally
            {
                _saving.Release();
            }
        }
        catch (ObjectDisposedException) { /* the invoice was just closed */ }
        catch (ApiConnectionException) { /* the next change or reconnect re-reads it */ }
        catch (ApiException) { /* idem */ }
    }

    /// <summary>What only the server knows: batch allocation, shortages, its warnings. The user's typing is never overwritten.</summary>
    private void ApplyServer(DraftDto saved)
    {
        _serverWarnings = saved.Warnings;
        var sent = Lines.Where(l => l.Quantity + l.Bonus > 0).ToList();
        for (var i = 0; i < sent.Count && i < saved.Lines.Count; i++)
        {
            var dto = saved.Lines[i];
            if (dto.ProductId != sent[i].ProductId) continue;
            sent[i].Available = dto.AvailableQty;
            sent[i].Expired = dto.ExpiredQty;
            sent[i].AllocationText = string.Join("  +  ", dto.Allocation.Select(a =>
                $"{InvTexts.Batch(a.BatchNo)} ({InvTexts.ExpiryText(a.ExpiryDate)}) × {a.Pieces.ToString(CultureInfo.InvariantCulture)}"));
            sent[i].HasProblem = dto.Shortage > 0 || dto.Allocation.Any(a => a.Expired);
        }
        Recalculate();
    }

    private void Load(DraftDto draft)
    {
        _loading = true;
        try
        {
            _version = draft.Version;
            SetCustomer(draft.Customer);
            foreach (var l in Lines) l.PropertyChanged -= OnLineChanged;
            Lines.Clear();
            foreach (var l in draft.Lines)
            {
                var line = NewLine(l.ProductId, l.ProductCode, l.ProductNameAr, l.ListPriceSdg, l.AvailableQty);
                line.QuantityText = l.Quantity.ToString(CultureInfo.InvariantCulture);
                line.BonusText = l.BonusQuantity.ToString(CultureInfo.InvariantCulture);
                line.PriceText = Numbers.Money(l.UnitPriceSdg);
                Lines.Add(line);
                _ = LoadBatchesAsync(line, l.BatchId);
            }
            Payments.Clear();
            foreach (var p in draft.Payments)
            {
                var payment = NewPayment(p.Method, p.Currency);
                payment.AmountText = p.Amount.ToString("0.##", CultureInfo.InvariantCulture);
                payment.Account = _options.BankAccounts.FirstOrDefault(a => a.Id == p.BankAccountId);
                payment.Bank = _options.Banks.FirstOrDefault(b => b.Id == p.BankId);
                payment.ChequeNo = p.ChequeNo;
                payment.TransactionNo = p.TransactionNo;
                payment.ChequeDate = p.ChequeDate?.ToDateTime(TimeOnly.MinValue);
                payment.Notes = p.Notes;
                Payments.Add(payment);
            }
            DiscountType = draft.DiscountType;
            DiscountText = draft.DiscountValue == 0 ? null : draft.DiscountValue.ToString("0.##", CultureInfo.InvariantCulture);
            Notes = draft.Notes;
        }
        finally
        {
            _loading = false;
        }
        _dirty = false;
        SaveState = _loc["Pos.Saved"];
        ApplyServer(draft);
    }

    private async Task LoadBatchesAsync(PosLineViewModel line, long? selected)
    {
        IReadOnlyList<PosBatchDto> batches;
        try { batches = await _api.GetBatchesAsync(line.ProductId); }
        catch (ApiException) { return; }           // the automatic batch still works
        catch (ApiConnectionException) { return; } // idem
        // Filling the list re-selects the saved batch: not a change by the user, so nothing to save.
        var before = _loading;
        _loading = true;
        try { line.SetBatches(batches, selected); }
        finally { _loading = before; }
    }

    public void Dispose()
    {
        _saveDelay?.Cancel();
        _saveDelay?.Dispose();
        _customerTyping?.Dispose();
        _productTyping?.Dispose();
        _saving.Dispose();
    }

    /// <summary>Stops pending saves (the draft is being deleted).</summary>
    public async Task StopAsync()
    {
        _saveDelay?.Cancel();
        _dirty = false;
        // A save on its way finishes first (at most a few seconds); never wait forever.
        if (await _saving.WaitAsync(TimeSpan.FromSeconds(10))) _saving.Release();
        else Serilog.Log.Warning("POS: draft {Draft} was still saving when it was closed", Id);
    }

    // ================================================================ confirm

    /// <summary>
    /// "Save invoice" (plan 13): saves the latest state and moves the invoice to Pending invoices. It needs a customer and an item (Q3);
    /// payments typed so far are kept and posted only at Confirm (Q2). No stock, debt or money effect.
    /// </summary>
    [RelayCommand(CanExecute = nameof(PaymentsComplete))]
    private Task SavePendingAsync() => RunAsync(async () =>
    {
        _saveDelay?.Cancel();
        var noCustomer = Customer is null;
        var noLines = !Lines.Any(l => l.Quantity + l.Bonus > 0);
        if (noCustomer || noLines)
        {
            CustomerMissing = noCustomer;
            LinesMissing = noLines;
            ErrorMessage = _loc["Pos.Pending.Needs"];
            return;
        }
        _dirty = true; // always send the latest state first
        if (!await SaveAsync()) return;
        await _api.SavePendingAsync(Id, new SavePendingRequest(_version));
        SavedAsPending?.Invoke(this, EventArgs.Empty);
    }, _loc);

    [RelayCommand(CanExecute = nameof(PaymentsComplete))]
    private Task ConfirmAsync() => RunAsync(async () =>
    {
        _saveDelay?.Cancel();
        _showInputErrors = true; // from now on, missing details are shown (plan 12 §1)
        _dirty = true; // always send the latest state before confirming
        if (!await SaveAsync()) return;
        var blocking = Warnings.Where(w => w.Blocking).Select(w => w.Text).ToList();
        if (blocking.Count > 0)
        {
            _dialogs.Error(_loc["Pos.FixFirst"] + Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, blocking.Select(b => "• " + b)));
            return;
        }
        var notes = Warnings.Select(w => "• " + w.Text).ToList();
        var question = string.Format(CultureInfo.CurrentCulture, _loc["Pos.ConfirmQuestion"], Customer?.Name, NetText, PaidText, RemainingText)
            + (ChangeText is null ? "" : Environment.NewLine + string.Format(CultureInfo.CurrentCulture, _loc["Pos.ConfirmChange"], ChangeText))
            + (notes.Count == 0 ? "" : Environment.NewLine + Environment.NewLine + _loc["Pos.ConfirmWarnings"] + Environment.NewLine + string.Join(Environment.NewLine, notes));
        if (!_dialogs.Confirm(question)) return;
        var invoice = await _api.ConfirmAsync(Id, new ConfirmDraftRequest(_version));
        Confirmed?.Invoke(this, invoice);
    }, _loc);

    private static T? Move<T>(ObservableCollection<T> items, T? current, int step) where T : class
    {
        if (items.Count == 0) return current;
        var index = current is null ? -1 : items.IndexOf(current);
        return items[Math.Clamp(index + step, 0, items.Count - 1)];
    }
}
