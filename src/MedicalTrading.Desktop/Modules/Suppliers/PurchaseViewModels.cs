using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MedicalTrading.ApiClient;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.ApiClient.Http;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Contracts.Suppliers;
using MedicalTrading.Contracts.Treasury;
using MedicalTrading.Desktop.Core;
using MedicalTrading.Desktop.Modules.Inventory;

namespace MedicalTrading.Desktop.Modules.Suppliers;

/// <summary>A choice of a filter combo box (null = all).</summary>
public sealed record PurchaseStatusOption(PurchaseInvoiceStatusDto? Value, string Text);

/// <summary>Purchase invoices tab (plan 11 §4): search by supplier, period and status; open, add, or pay the supplier.</summary>
public sealed partial class PurchaseInvoicesViewModel : ViewModelBase, ISuppliersTab
{
    private readonly SuppliersApi _api;
    private readonly InventoryApi _inventory;
    private readonly LocalizationService _loc;
    private readonly Dialogs _dialogs;
    private readonly AuthSession _session;
    private long? _supplierId;

    public PurchaseInvoicesViewModel(SuppliersApi api, InventoryApi inventory, LocalizationService loc, Dialogs dialogs, AuthSession session)
    {
        _api = api;
        _inventory = inventory;
        _loc = loc;
        _dialogs = dialogs;
        _session = session;
        Statuses =
        [
            new(null, loc["Tre.AllStatuses"]),
            new(PurchaseInvoiceStatusDto.Posted, loc["Pur.Status.Posted"]),
            new(PurchaseInvoiceStatusDto.Cancelled, loc["Pur.Status.Cancelled"]),
        ];
        Status = Statuses[0];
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

    /// <summary>Asks the page to open "Pay a supplier" on this supplier.</summary>
    public event EventHandler<long>? PayRequested;

    public string Title => _loc["Sup.Tab.Invoices"];
    public bool CanCreate => _session.Has(Permissions.Purchases.InvoicesCreate);
    public bool CanPay => _session.Has(Permissions.Suppliers.Pay);
    public PartySearch SupplierSearch { get; }
    public IReadOnlyList<PurchaseStatusOption> Statuses { get; }
    public ObservableCollection<PurchaseInvoiceListItemDto> Invoices { get; } = [];

    [ObservableProperty] public partial string? Search { get; set; }
    [ObservableProperty] public partial DateTime? FromDate { get; set; }
    [ObservableProperty] public partial DateTime? ToDate { get; set; }
    [ObservableProperty] public partial PurchaseStatusOption? Status { get; set; }
    [ObservableProperty] public partial bool UnpaidOnly { get; set; }
    [ObservableProperty] public partial PurchaseInvoiceListItemDto? Selected { get; set; }
    [ObservableProperty] public partial string? Summary { get; set; }

    public Task LoadAsync() => FindAsync();

    [RelayCommand]
    private Task FindAsync() => RunAsync(async () =>
    {
        if (string.IsNullOrWhiteSpace(SupplierSearch.SearchText)) _supplierId = null;
        var page = await _api.SearchInvoicesAsync(new PurchaseInvoiceQuery
        {
            Search = Search, SupplierId = _supplierId, From = InvTexts.ToDate(FromDate), To = InvTexts.ToDate(ToDate), Status = Status?.Value,
            UnpaidOnly = UnpaidOnly, PageSize = 500,
        });
        Invoices.Clear();
        foreach (var i in page.Items) Invoices.Add(i);
        Summary = string.Format(CultureInfo.CurrentCulture, _loc["Pur.Summary"], page.TotalCount, page.Items.Count(i => i.IsOverdue));
    }, _loc);

    [RelayCommand]
    private void ClearFilters()
    {
        Search = null;
        SupplierSearch.SetText(null);
        _supplierId = null;
        FromDate = ToDate = null;
        Status = Statuses[0];
        UnpaidOnly = false;
        _ = FindAsync();
    }

    [RelayCommand]
    private Task NewAsync() => NewInvoiceAsync(_supplierId);

    [RelayCommand]
    private Task OpenAsync(PurchaseInvoiceListItemDto? row) => (row ?? Selected) is { } r ? OpenInvoiceAsync(r.Id) : Task.CompletedTask;

    [RelayCommand]
    private void Pay()
    {
        if (Selected is { } r) PayRequested?.Invoke(this, r.SupplierId);
    }

    public async Task NewInvoiceAsync(long? supplierId)
    {
        if (await ShowEditorAsync(null, supplierId)) await FindAsync();
    }

    public async Task OpenInvoiceAsync(long id)
    {
        if (await ShowEditorAsync(id, null)) await FindAsync();
    }

    private async Task<bool> ShowEditorAsync(long? id, long? supplierId)
    {
        var editor = new PurchaseInvoiceEditorViewModel(_api, _inventory, _loc, _dialogs, _session);
        try
        {
            await editor.InitAsync(id, supplierId);
        }
        catch (ApiConnectionException ex)
        {
            _dialogs.Error(string.Format(CultureInfo.CurrentCulture, _loc["Error.Connection"], ex.Server));
            return false;
        }
        catch (ApiException ex)
        {
            _dialogs.Error(ex.Message);
            return false;
        }
        var window = new PurchaseInvoiceWindow(editor) { Owner = Application.Current?.MainWindow };
        window.ShowDialog();
        return editor.Changed;
    }
}

/// <summary>One line of the purchase invoice editor (a product + batch + expiry).</summary>
public sealed partial class PurchaseLineRow : ObservableObject
{
    public PurchaseLineRow(PurchaseProductDto p)
    {
        ProductId = p.Id;
        Code = p.Code;
        Name = p.NameAr;
        HasExpiry = p.HasExpiry;
        CurrentRetailSdg = p.RetailPriceSdg;
        LastCostSdg = p.LastCostSdg;
        QuantityText = "1";
        BonusText = "0";
    }

    public PurchaseLineRow(PurchaseInvoiceLineDto l)
    {
        ProductId = l.ProductId;
        Code = l.ProductCode;
        Name = l.ProductNameAr;
        HasExpiry = l.HasExpiry;
        CurrentRetailSdg = l.CurrentRetailPriceSdg;
        LastCostSdg = l.UnitCostSdg;
        BatchNo = l.BatchNo;
        ExpiryDate = l.ExpiryDate?.ToDateTime(TimeOnly.MinValue);
        QuantityText = l.Quantity.ToString(CultureInfo.InvariantCulture);
        BonusText = l.BonusQuantity.ToString(CultureInfo.InvariantCulture);
        PriceText = l.UnitPrice.ToString("0.####", CultureInfo.InvariantCulture);
        NewRetailText = l.NewRetailPriceSdg?.ToString("0.##", CultureInfo.InvariantCulture);
    }

    public long ProductId { get; }
    public string Code { get; }
    public string Name { get; }
    public bool HasExpiry { get; }
    public decimal CurrentRetailSdg { get; }
    public decimal? LastCostSdg { get; }
    public string CurrentRetailText => Numbers.Money(CurrentRetailSdg);
    public string? LastCostText => LastCostSdg is { } c ? Numbers.Money(c) : null;

    [ObservableProperty] public partial string? BatchNo { get; set; }
    [ObservableProperty] public partial DateTime? ExpiryDate { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(LineTotal))] public partial string? QuantityText { get; set; }
    [ObservableProperty] public partial string? BonusText { get; set; }
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(LineTotal))] public partial string? PriceText { get; set; }
    [ObservableProperty] public partial string? NewRetailText { get; set; }

    public int Quantity => int.TryParse(QuantityText?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var q) ? q : 0;
    public int Bonus => int.TryParse(BonusText?.Trim() is { Length: > 0 } b ? b : "0", NumberStyles.None, CultureInfo.InvariantCulture, out var q) ? q : -1;
    public decimal Price => Numbers.TryParseDecimal(PriceText, out var p) ? p : -1;
    public decimal LineTotal => Price < 0 ? 0 : decimal.Round(Quantity * Price, 2);

    /// <summary>Null when a number cannot be read (the editor says which line).</summary>
    public PurchaseLineInput? ToInput()
    {
        if (Quantity <= 0 || Bonus < 0 || Price < 0) return null;
        decimal? retail = null;
        if (!string.IsNullOrWhiteSpace(NewRetailText))
        {
            if (!Numbers.TryParseDecimal(NewRetailText, out var r) || r <= 0) return null;
            retail = r;
        }
        return new PurchaseLineInput(ProductId, BatchNo?.Trim(), HasExpiry ? InvTexts.ToDate(ExpiryDate) : null, Quantity, Bonus, Price, retail);
    }
}

/// <summary>
/// New / open purchase invoice (plan 11 §4): supplier, supplier's invoice no., dates, currency, lines (batch, expiry, quantity, free pieces,
/// price, new selling price), discount, paid now, attachments; edit or cancel while its stock is untouched (A5).
/// Plan 12 §4: a live summary (items, pieces + bonus, totals in SDG and USD, the rate of the invoice date), money paid at once converted
/// at the invoice's rate, and a quick "New product" that is added as a line.
/// </summary>
public sealed partial class PurchaseInvoiceEditorViewModel : ViewModelBase
{
    private readonly SuppliersApi _api;
    private readonly InventoryApi _inventory;
    private readonly LocalizationService _loc;
    private readonly Dialogs _dialogs;
    private readonly AuthSession _session;
    private Guid _requestId = Guid.NewGuid();
    private int _version;
    private int _paymentTermsDays;
    private bool _applying;
    private int _rateRequest;

    public PurchaseInvoiceEditorViewModel(SuppliersApi api, InventoryApi inventory, LocalizationService loc, Dialogs dialogs, AuthSession session)
    {
        _api = api;
        _inventory = inventory;
        _loc = loc;
        _dialogs = dialogs;
        _session = session;
        SupplierSearch = new PartySearch(async (q, ct) => [.. (await api.LookupAsync(q, ct)).Where(s => s.IsActive).Select(SupTexts.Suggestion)], loc)
        {
            Hint = loc["Sup.SearchHint"],
        };
        SupplierSearch.Chosen += (_, s) => ChooseSupplier((SupplierLookupDto)s.Item!);
        ProductSearch = new PartySearch(async (q, ct) => [.. (await api.SearchProductsAsync(q, ct)).Select(p => new PartySuggestion(p.Id, p.NameAr,
            string.Join("  ·  ", new[] { p.Code, p.Barcode, p.NameEn }.Where(x => !string.IsNullOrEmpty(x))), null,
            string.Format(CultureInfo.CurrentCulture, loc["Pur.InStock"], p.Stock), p))], loc)
        {
            ClearAfterPick = true,
            Hint = loc["Pur.ProductHint"],
        };
        ProductSearch.Chosen += (_, p) => AddLine((PurchaseProductDto)p.Item!);
        Payments = new PaymentRowsViewModel(PaymentSide.WePay, loc);
        Payments.TotalChanged += (_, _) =>
        {
            SaveCommand.NotifyCanExecuteChanged();
            Recalculate();
        };
        Lines.CollectionChanged += (_, _) => Recalculate();
    }

    /// <summary>True once something was saved (the list reloads).</summary>
    public bool Changed { get; private set; }

    public PartySearch SupplierSearch { get; }
    public PartySearch ProductSearch { get; }
    public PaymentRowsViewModel Payments { get; }
    public ObservableCollection<PurchaseLineRow> Lines { get; } = [];
    public ObservableCollection<PurchaseAttachmentDto> Attachments { get; } = [];
    public ObservableCollection<InvoiceSettlementDto> Settlements { get; } = [];
    public IReadOnlyList<CurrencyDto> Currencies { get; } = [CurrencyDto.Sdg, CurrencyDto.Usd];
    public IReadOnlyList<DiscountTypeDto> DiscountTypes { get; } = [DiscountTypeDto.None, DiscountTypeDto.Amount, DiscountTypeDto.Percent];

    public bool CanPay => _session.Has(Permissions.Suppliers.Pay);
    public bool CanChangePrice => _session.Has(Permissions.Inventory.ProductsManage) || _session.User?.Roles.Contains(SystemRoles.Administrator) == true;
    /// <summary>"New product" from the invoice (plan 12 §4.4): only users who may manage products.</summary>
    public bool CanAddProduct => CanChangePrice;
    public bool CanAttach => _session.Has(Permissions.Purchases.InvoicesCreate) && Id is not null;

    [ObservableProperty] public partial long? Id { get; set; }
    [ObservableProperty] public partial string? InvoiceNo { get; set; }
    [ObservableProperty] public partial long? SupplierId { get; set; }
    [ObservableProperty] public partial string? SupplierName { get; set; }
    [ObservableProperty] public partial string? SupplierInvoiceNo { get; set; }
    [ObservableProperty] public partial DateTime? InvoiceDate { get; set; } = DateTime.Today;
    [ObservableProperty] public partial DateTime? DueDate { get; set; }
    [ObservableProperty] public partial CurrencyDto Currency { get; set; } = CurrencyDto.Sdg;
    [ObservableProperty] public partial DiscountTypeDto DiscountType { get; set; } = DiscountTypeDto.None;
    [ObservableProperty] public partial string? DiscountText { get; set; }
    [ObservableProperty] public partial string? Notes { get; set; }
    [ObservableProperty] public partial string? CancelReason { get; set; }
    [ObservableProperty] public partial bool IsCancelled { get; set; }
    [ObservableProperty] public partial bool ServerCanEdit { get; set; } = true;
    [ObservableProperty] public partial string? LockedReason { get; set; }
    /// <summary>The rate of the invoice date (a saved invoice: its own rate). Null = no rate set yet.</summary>
    [ObservableProperty] public partial decimal? InvoiceRate { get; set; }
    // Live summary (plan 12 §4.2)
    [ObservableProperty] public partial string? ItemsText { get; set; }
    [ObservableProperty] public partial string? SubtotalText { get; set; }
    [ObservableProperty] public partial string? DiscountAmountText { get; set; }
    [ObservableProperty] public partial string? TotalSdgText { get; set; }
    [ObservableProperty] public partial string? TotalUsdText { get; set; }
    [ObservableProperty] public partial string? RateText { get; set; }
    [ObservableProperty] public partial string? CreditText { get; set; }
    [ObservableProperty] public partial string? PaidText { get; set; }
    [ObservableProperty] public partial string? DueHint { get; set; }
    [ObservableProperty] public partial string? StatusMessage { get; set; }
    [ObservableProperty] public partial PurchaseLineRow? SelectedLine { get; set; }
    [ObservableProperty] public partial PurchaseAttachmentDto? SelectedAttachment { get; set; }
    [ObservableProperty] public partial string? Header { get; set; }

    public bool IsNew => Id is null;
    /// <summary>A new invoice needs purchases.invoices.create; a posted one needs purchases.invoices.edit and untouched stock.</summary>
    public bool IsEditable => !IsCancelled && (IsNew ? _session.Has(Permissions.Purchases.InvoicesCreate)
        : _session.Has(Permissions.Purchases.InvoicesEdit) && ServerCanEdit);
    public bool CanCancel => !IsNew && !IsCancelled && ServerCanEdit && _session.Has(Permissions.Purchases.InvoicesEdit);
    public bool ShowPayments => IsNew && CanPay;
    public bool HasLockedReason => !string.IsNullOrEmpty(LockedReason) && !IsCancelled;

    partial void OnIdChanged(long? value) => RefreshState();
    partial void OnIsCancelledChanged(bool value) => RefreshState();
    partial void OnServerCanEditChanged(bool value) => RefreshState();
    partial void OnLockedReasonChanged(string? value) => OnPropertyChanged(nameof(HasLockedReason));
    partial void OnCurrencyChanged(CurrencyDto value)
    {
        Payments.CashCurrency = value; // R22: cash paid with the invoice defaults to the invoice's currency
        Recalculate();
    }
    partial void OnDiscountTypeChanged(DiscountTypeDto value) => Recalculate();
    partial void OnDiscountTextChanged(string? value) => Recalculate();
    partial void OnInvoiceDateChanged(DateTime? value)
    {
        UpdateDueHint();
        // A saved invoice with payments keeps its rate (as the server does); otherwise the rate follows the date.
        if (!_applying && (IsNew || Settlements.Count == 0)) _ = LoadRateAsync();
    }

    partial void OnInvoiceRateChanged(decimal? value)
    {
        Payments.FixedRate = value;
        Recalculate();
    }

    /// <summary>Asks the server for the rate of the invoice date; an older answer that arrives late is ignored.</summary>
    private async Task LoadRateAsync()
    {
        var request = ++_rateRequest;
        var date = InvTexts.ToDate(InvoiceDate) ?? DateOnly.FromDateTime(DateTime.Today);
        decimal? rate;
        try
        {
            rate = (await _api.GetRateAsync(date)).Rate;
        }
        catch (ApiException)
        {
            rate = null;
        }
        if (request == _rateRequest) InvoiceRate = rate;
    }
    partial void OnDueDateChanged(DateTime? value) => UpdateDueHint();

    private void RefreshState()
    {
        OnPropertyChanged(nameof(IsNew));
        OnPropertyChanged(nameof(IsEditable));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(ShowPayments));
        SaveCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanAttach));
        OnPropertyChanged(nameof(HasLockedReason));
    }

    public async Task InitAsync(long? id, long? supplierId)
    {
        if (CanPay && id is null) Payments.Options = await _api.GetPaymentOptionsAsync();
        if (id is { } existing)
        {
            Apply(await _api.GetInvoiceAsync(existing));
            return;
        }
        Header = _loc["Pur.NewTitle"];
        await LoadRateAsync();
        if (supplierId is { } sid)
        {
            var s = await _api.GetAsync(sid);
            if (s.IsActive)
                ChooseSupplier(new SupplierLookupDto(s.Id, s.Code, s.Name, s.Phone, s.DefaultCurrency, s.PaymentTermsDays, s.BalanceSdg, s.IsActive));
        }
        Recalculate();
    }

    private void ChooseSupplier(SupplierLookupDto s)
    {
        SupplierId = s.Id;
        SupplierName = $"{s.Code}  {s.Name}";
        SupplierSearch.SetText(s.Name);
        _paymentTermsDays = s.PaymentTermsDays;
        if (IsNew) Currency = s.DefaultCurrency;
        UpdateDueHint();
    }

    private void AddLine(PurchaseProductDto product)
    {
        var row = new PurchaseLineRow(product);
        if (product.LastCostSdg is { } cost && Currency == CurrencyDto.Sdg) row.PriceText = cost.ToString("0.##", CultureInfo.InvariantCulture);
        row.PropertyChanged += (_, _) => Recalculate();
        Lines.Add(row);
        SelectedLine = row;
    }

    [RelayCommand]
    private void RemoveLine(PurchaseLineRow? row)
    {
        if ((row ?? SelectedLine) is { } r && IsEditable) Lines.Remove(r);
    }

    /// <summary>Puts the invoice total into the payment row whose method and currency were chosen (plan 12 §3b).</summary>
    [RelayCommand]
    private void PayAll()
    {
        if (Payments.Options is null) return;
        ErrorMessage = null;
        var sdg = TotalSdg();
        if (sdg > 0 && !Payments.FillDue(sdg)) ErrorMessage = _loc["Pay.ChooseMethodCurrency"];
    }

    /// <summary>Every paid-at-once row has its method and currency (plan 12 §3b).</summary>
    private bool CanSave() => !ShowPayments || Payments.IsComplete;

    private (decimal Subtotal, decimal Discount, decimal Total) Totals()
    {
        var subtotal = Lines.Sum(l => l.LineTotal);
        var value = Numbers.TryParseDecimal(DiscountText, out var d) && d > 0 ? d : 0;
        var discount = DiscountType switch
        {
            DiscountTypeDto.Amount => Math.Min(value, subtotal),
            DiscountTypeDto.Percent => decimal.Round(subtotal * Math.Min(value, 100) / 100, 2),
            _ => 0,
        };
        return (subtotal, discount, subtotal - discount);
    }

    /// <summary>The invoice total in SDG (a USD invoice at the invoice rate; 0 while that rate is unknown).</summary>
    private decimal TotalSdg()
    {
        var (_, _, total) = Totals();
        return Currency == CurrencyDto.Sdg ? total : InvoiceRate is > 0 ? decimal.Round(total * InvoiceRate.Value, 2) : 0;
    }

    /// <summary>The live summary (plan 12 §4.2, Q8): lines and pieces with the bonus pieces apart, totals in both currencies, the rate.</summary>
    private void Recalculate()
    {
        var (subtotal, discount, total) = Totals();
        var cur = SupTexts.Currency(Currency);
        var bonus = Lines.Sum(l => Math.Max(l.Bonus, 0));
        ItemsText = string.Format(CultureInfo.CurrentCulture, _loc["Pur.Sum.Items"], Lines.Count, Lines.Sum(l => l.Quantity))
            + (bonus > 0 ? string.Format(CultureInfo.CurrentCulture, _loc["Pur.Sum.Bonus"], bonus) : "");
        SubtotalText = $"{Numbers.Money(subtotal)} {cur}";
        DiscountAmountText = discount > 0 ? $"- {Numbers.Money(discount)} {cur}" : null;
        var rate = InvoiceRate is > 0 ? InvoiceRate : null;
        var sdg = Currency == CurrencyDto.Sdg ? total : rate is { } r1 ? decimal.Round(total * r1, 2) : (decimal?)null;
        var usd = Currency == CurrencyDto.Usd ? total : rate is { } r2 ? decimal.Round(total / r2, 2) : (decimal?)null;
        TotalSdgText = sdg is { } s ? Numbers.Money(s) : "-";
        TotalUsdText = usd is { } u ? "$ " + Numbers.Money(u) : "-";
        RateText = rate is { } r ? Numbers.Rate(r) : _loc["Pur.Sum.NoRate"];
        var paid = ShowPayments ? Payments.TotalSdg : 0;
        CreditText = paid > 0 && sdg is { } due
            ? string.Format(CultureInfo.CurrentCulture, _loc["Pur.Sum.Credit"], Numbers.Money(paid), Numbers.Money(Math.Max(0, due - paid)))
            : null;
    }

    /// <summary>Plan 12 §4.4: a quick product form; the new product becomes a line of this invoice (it has no stock until the invoice is saved).</summary>
    [RelayCommand]
    private void NewProduct()
    {
        if (!CanAddProduct || !IsEditable) return;
        var form = new QuickProductViewModel(_inventory, _loc);
        var window = new QuickProductWindow(form) { Owner = Application.Current?.Windows.OfType<PurchaseInvoiceWindow>().FirstOrDefault(w => w.DataContext == this) };
        if (window.ShowDialog() != true || form.Saved is not { } p) return;
        AddLine(new PurchaseProductDto(p.Id, p.Code, p.Barcode, p.NameAr, p.NameEn, p.HasExpiry, p.RetailPriceSdg, null, 0));
    }

    private void UpdateDueHint()
    {
        if (DueDate is not null || InvoiceDate is not { } date || SupplierId is null)
        {
            DueHint = null;
            return;
        }
        DueHint = string.Format(CultureInfo.CurrentCulture, _loc["Pur.DueHint"], _paymentTermsDays,
            date.AddDays(_paymentTermsDays).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    [RelayCommand(CanExecute = nameof(CanSave))]
    private Task SaveAsync()
    {
        StatusMessage = ErrorMessage = null;
        if (SupplierId is not { } supplierId)
        {
            ErrorMessage = _loc["Pur.ChooseSupplier"];
            return Task.CompletedTask;
        }
        if (Lines.Count == 0)
        {
            ErrorMessage = _loc["Pur.NoLines"];
            return Task.CompletedTask;
        }
        List<PurchaseLineInput> lines = [];
        for (var i = 0; i < Lines.Count; i++)
        {
            if (Lines[i].ToInput() is not { } input)
            {
                ErrorMessage = string.Format(CultureInfo.CurrentCulture, _loc["Pur.BadLine"], i + 1, Lines[i].Name);
                return Task.CompletedTask;
            }
            lines.Add(input);
        }
        var discount = 0m;
        if (DiscountType != DiscountTypeDto.None && !Numbers.TryParseDecimal(DiscountText, out discount))
        {
            ErrorMessage = _loc["Pur.BadDiscount"];
            return Task.CompletedTask;
        }
        var payments = ShowPayments ? Payments.ToSupplierParts() : [];
        var (_, _, total) = Totals();
        var question = IsNew
            ? string.Format(CultureInfo.CurrentCulture, _loc["Pur.ConfirmPost"], Numbers.Money(total), SupTexts.Currency(Currency), SupplierName)
              + (payments.Count > 0 ? Environment.NewLine + string.Format(CultureInfo.CurrentCulture, _loc["Pur.ConfirmPaid"], Numbers.Money(Payments.TotalSdg)) : "")
            : string.Format(CultureInfo.CurrentCulture, _loc["Pur.ConfirmEdit"], InvoiceNo);
        if (!_dialogs.Confirm(question)) return Task.CompletedTask;
        var request = new SavePurchaseInvoiceRequest(supplierId, SupplierInvoiceNo?.Trim() ?? "", InvTexts.ToDate(InvoiceDate) ?? DateOnly.FromDateTime(DateTime.Today),
            InvTexts.ToDate(DueDate), Currency, DiscountType, DiscountType == DiscountTypeDto.None ? 0 : discount, Notes, lines, payments, _requestId, _version);
        return RunAsync(async () =>
        {
            var saved = await _api.SaveInvoiceAsync(Id, request);
            Changed = true;
            _requestId = Guid.NewGuid();
            Apply(saved);
            Payments.Clear();
            StatusMessage = string.Format(CultureInfo.CurrentCulture, _loc["Pur.Saved"], saved.InvoiceNo);
        }, _loc);
    }

    [RelayCommand]
    private Task CancelInvoiceAsync()
    {
        if (Id is not { } id) return Task.CompletedTask;
        if (!_dialogs.Confirm(string.Format(CultureInfo.CurrentCulture, _loc["Pur.ConfirmCancel"], InvoiceNo))) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            Apply(await _api.CancelInvoiceAsync(id, new CancelPurchaseInvoiceRequest(CancelReason, _version)));
            Changed = true;
            StatusMessage = string.Format(CultureInfo.CurrentCulture, _loc["Pur.Cancelled"], InvoiceNo);
        }, _loc);
    }

    [RelayCommand]
    private Task AddAttachmentAsync()
    {
        if (Id is not { } id) return Task.CompletedTask;
        var path = _dialogs.OpenFile(_loc["Pur.AttachmentFilter"]);
        if (path is null) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            var info = new FileInfo(path);
            if (info.Length > 10 * 1024 * 1024)
            {
                ErrorMessage = _loc["Pur.AttachmentTooBig"];
                return;
            }
            var type = info.Extension.ToLowerInvariant() switch
            {
                ".pdf" => "application/pdf",
                ".png" => "image/png",
                _ => "image/jpeg",
            };
            var added = await _api.AddAttachmentAsync(id, new UploadAttachmentRequest(info.Name, type, await File.ReadAllBytesAsync(path)));
            Attachments.Add(added);
        }, _loc);
    }

    [RelayCommand]
    private Task OpenAttachmentAsync(PurchaseAttachmentDto? attachment)
    {
        if ((attachment ?? SelectedAttachment) is not { } a) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            var content = await _api.GetAttachmentAsync(a.Id);
            var folder = Path.Combine(Path.GetTempPath(), "Tawkeeli", "attachments");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"{a.Id}-{Path.GetFileName(content.FileName)}");
            await File.WriteAllBytesAsync(path, content.Content);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }, _loc);
    }

    [RelayCommand]
    private Task DeleteAttachmentAsync(PurchaseAttachmentDto? attachment)
    {
        if ((attachment ?? SelectedAttachment) is not { } a) return Task.CompletedTask;
        if (!_dialogs.Confirm(string.Format(CultureInfo.CurrentCulture, _loc["Pur.ConfirmDeleteAttachment"], a.FileName))) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            await _api.DeleteAttachmentAsync(a.Id);
            Attachments.Remove(a);
        }, _loc);
    }

    private void Apply(PurchaseInvoiceDto i)
    {
        _applying = true;
        try
        {
            ApplyCore(i);
        }
        finally
        {
            _applying = false;
        }
    }

    private void ApplyCore(PurchaseInvoiceDto i)
    {
        Id = i.Id;
        InvoiceNo = i.InvoiceNo;
        _version = i.Version;
        Header = string.Format(CultureInfo.CurrentCulture, _loc["Pur.Title"], i.InvoiceNo);
        SupplierId = i.SupplierId;
        SupplierName = $"{i.SupplierCode}  {i.SupplierName}";
        SupplierSearch.SetText(i.SupplierName);
        SupplierInvoiceNo = i.SupplierInvoiceNo;
        InvoiceDate = i.InvoiceDate.ToDateTime(TimeOnly.MinValue);
        DueDate = i.DueDate.ToDateTime(TimeOnly.MinValue);
        Currency = i.Currency;
        DiscountType = i.DiscountType;
        DiscountText = i.DiscountType == DiscountTypeDto.None ? null : i.DiscountValue.ToString("0.##", CultureInfo.InvariantCulture);
        Notes = i.Notes;
        IsCancelled = i.Status == PurchaseInvoiceStatusDto.Cancelled;
        ServerCanEdit = i.CanEdit;
        LockedReason = i.LockedReason;
        Lines.Clear();
        foreach (var l in i.Lines)
        {
            var row = new PurchaseLineRow(l);
            row.PropertyChanged += (_, _) => Recalculate();
            Lines.Add(row);
        }
        Attachments.Clear();
        foreach (var a in i.Attachments) Attachments.Add(a);
        Settlements.Clear();
        foreach (var s in i.Settlements) Settlements.Add(s);
        var cur = SupTexts.Currency(i.Currency);
        PaidText = IsCancelled
            ? _loc["Pur.Status.Cancelled"]
            : string.Format(CultureInfo.CurrentCulture, _loc["Pur.PaidText"], Numbers.Money(i.Paid), Numbers.Money(i.Remaining), cur,
                i.Currency == CurrencyDto.Usd ? string.Format(CultureInfo.CurrentCulture, _loc["Pur.AtRate"], Numbers.Rate(i.ExchangeRate)) : "");
        InvoiceRate = i.ExchangeRate > 0 ? i.ExchangeRate : null;
        Recalculate();
    }
}
