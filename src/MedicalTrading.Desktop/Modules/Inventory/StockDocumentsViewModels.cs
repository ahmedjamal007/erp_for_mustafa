using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MedicalTrading.ApiClient;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Desktop.Core;

namespace MedicalTrading.Desktop.Modules.Inventory;

/// <summary>A line being typed in a new stock receipt.</summary>
public sealed partial class ReceiptLineRow : ObservableObject
{
    public long ProductId { get; init; }
    public required string Product { get; init; }

    /// <summary>False for products without an expiry date: the date is not asked.</summary>
    public bool HasExpiry { get; init; } = true;

    [ObservableProperty] public partial string? BatchNo { get; set; }
    [ObservableProperty] public partial DateTime? Expiry { get; set; }
    [ObservableProperty] public partial string? QuantityText { get; set; }
    [ObservableProperty] public partial string? CostText { get; set; }
    /// <summary>The selling price, filled with the product's price; changing it updates the product (plan 12 §2).</summary>
    [ObservableProperty] public partial string? RetailText { get; set; }
    /// <summary>Only users who may manage products can change the selling price.</summary>
    public bool CanEditRetail { get; init; }
    public bool RetailLocked => !CanEditRetail;
}

/// <summary>Stock receipts tab: list with details, and a new-receipt editor (plan 06 §4).</summary>
public sealed partial class ReceiptsViewModel : ViewModelBase, IInventoryTab
{
    private readonly InventoryApi _api;
    private readonly LocalizationService _loc;
    private readonly Dialogs _dialogs;
    private Guid _requestId;

    public ReceiptsViewModel(InventoryApi api, AuthSession session, LocalizationService loc, Dialogs dialogs)
    {
        _api = api;
        _loc = loc;
        _dialogs = dialogs;
        CanCreate = session.Has(Permissions.Inventory.ReceiptsCreate);
        SeeCosts = session.Has(Permissions.Inventory.CostsView);
        var canChangePrice = session.Has(Permissions.Inventory.ProductsManage);
        Picker = new ProductPicker(api, loc);
        // The buying price is left empty on purpose: it must be typed (0 is fine for gifts and samples).
        Picker.Chosen += (_, p) => Lines.Add(new ReceiptLineRow
        {
            ProductId = p.Id, Product = $"{p.Code}  {p.NameAr}", HasExpiry = p.HasExpiry, QuantityText = "1",
            RetailText = p.RetailPriceSdg > 0 ? Numbers.Money(p.RetailPriceSdg) : null, CanEditRetail = canChangePrice,
        });
    }

    public string Title => _loc["Inv.Tab.Receipts"];
    public bool CanCreate { get; }
    public bool SeeCosts { get; }
    public ProductPicker Picker { get; }

    public ObservableCollection<StockReceiptDto> Receipts { get; } = [];
    public ObservableCollection<StockReceiptLineDto> SelectedLines { get; } = [];
    public ObservableCollection<ReceiptLineRow> Lines { get; } = [];

    [ObservableProperty] public partial DateTime? FromDate { get; set; } = DateTime.Today.AddDays(-30);
    [ObservableProperty] public partial DateTime? ToDate { get; set; } = DateTime.Today;
    [ObservableProperty] public partial StockReceiptDto? Selected { get; set; }
    [ObservableProperty] public partial bool IsEditing { get; set; }
    [ObservableProperty] public partial DateTime? ReceiptDate { get; set; }
    [ObservableProperty] public partial string? Notes { get; set; }
    [ObservableProperty] public partial ReceiptLineRow? SelectedLine { get; set; }
    [ObservableProperty] public partial string? StatusMessage { get; set; }

    public Task LoadAsync() => RunAsync(LoadListAsync, _loc);

    [RelayCommand]
    private Task RefreshAsync() => RunAsync(LoadListAsync, _loc);

    partial void OnSelectedChanged(StockReceiptDto? value)
    {
        if (value is not null) _ = RunAsync(async () =>
        {
            var full = await _api.GetReceiptAsync(value.Id);
            SelectedLines.Clear();
            foreach (var l in full.Lines) SelectedLines.Add(l);
        }, _loc);
    }

    [RelayCommand]
    private void New()
    {
        _requestId = Guid.NewGuid(); // one id per form: saving twice cannot create two receipts
        ReceiptDate = DateTime.Today;
        Notes = null;
        Lines.Clear();
        StatusMessage = ErrorMessage = null;
        IsEditing = true;
    }

    [RelayCommand]
    private void CancelEdit() => IsEditing = false;

    [RelayCommand]
    private void RemoveLine(ReceiptLineRow? line)
    {
        if (line is not null) Lines.Remove(line);
    }

    [RelayCommand]
    private Task SaveAsync()
    {
        StatusMessage = null;
        var input = new List<StockReceiptLineInput>();
        for (var i = 0; i < Lines.Count; i++)
        {
            var l = Lines[i];
            if ((l.HasExpiry && l.Expiry is null)
                || !int.TryParse(l.QuantityText?.Trim().Replace(",", "", StringComparison.Ordinal), NumberStyles.Integer, CultureInfo.InvariantCulture, out var qty)
                || !Numbers.TryParseDecimal(l.CostText, out var cost) || cost < 0
                || !Numbers.TryParseDecimal(l.RetailText, out var retail) || retail <= 0)
            {
                ErrorMessage = string.Format(CultureInfo.CurrentCulture, _loc["Inv.LineIncomplete"], i + 1);
                return Task.CompletedTask;
            }
            input.Add(new StockReceiptLineInput(l.ProductId, l.BatchNo, l.HasExpiry ? InvTexts.ToDate(l.Expiry) : null, qty, cost, retail));
        }
        if (input.Count == 0)
        {
            ErrorMessage = _loc["Inv.AddItems"];
            return Task.CompletedTask;
        }
        if (!_dialogs.Confirm(string.Format(CultureInfo.CurrentCulture, _loc["Inv.ConfirmReceipt"], input.Count, input.Sum(l => l.Quantity))))
            return Task.CompletedTask;

        return RunAsync(async () =>
        {
            var saved = await _api.CreateReceiptAsync(new CreateStockReceiptRequest(
                DateOnly.FromDateTime(ReceiptDate ?? DateTime.Today), Notes, input, _requestId));
            IsEditing = false;
            await LoadListAsync();
            Selected = Receipts.FirstOrDefault(r => r.Id == saved.Id);
            StatusMessage = string.Format(CultureInfo.CurrentCulture, _loc["Inv.ReceiptSaved"], saved.Number);
        }, _loc);
    }

    private async Task LoadListAsync()
    {
        var page = await _api.GetReceiptsAsync(InvTexts.ToDate(FromDate), InvTexts.ToDate(ToDate));
        Receipts.Clear();
        foreach (var r in page.Items) Receipts.Add(r);
        SelectedLines.Clear();
    }
}

/// <summary>A line being added to an adjustment request.</summary>
public sealed record AdjustmentLineRow(long BatchId, string Product, string BatchNo, string Expiry, int CurrentQuantity, int Change);

/// <summary>Adjustments tab: requests (anyone with the permission) and Approve / Reject (managers), plan 06 I13.</summary>
public sealed partial class AdjustmentsViewModel : ViewModelBase, IInventoryTab
{
    private readonly InventoryApi _api;
    private readonly LocalizationService _loc;
    private readonly Dialogs _dialogs;
    private Guid _requestId;

    public AdjustmentsViewModel(InventoryApi api, AuthSession session, LocalizationService loc, Dialogs dialogs)
    {
        _api = api;
        _loc = loc;
        _dialogs = dialogs;
        CanRequest = session.Has(Permissions.Inventory.AdjustmentsRequest);
        CanApprove = session.Has(Permissions.Inventory.AdjustmentsApprove);
        Picker = new ProductPicker(api, loc);
        Picker.Chosen += async (_, p) => await LoadBatchesAsync(p);
        StatusFilters = [.. new AdjustmentStatusDto?[] { AdjustmentStatusDto.Pending, AdjustmentStatusDto.Approved, AdjustmentStatusDto.Rejected, null }
            .Select(s => new Option<AdjustmentStatusDto?>(s, s is null ? loc["Inv.All"] : loc[$"Inv.Status.{s}"]))];
        Reasons = [.. Enum.GetValues<AdjustmentReasonDto>().Select(r => new Option<AdjustmentReasonDto>(r, loc[$"Inv.Reason.{r}"]))];
        StatusFilter = StatusFilters[0];
    }

    public string Title => _loc["Inv.Tab.Adjustments"];
    public bool CanRequest { get; }
    public bool CanApprove { get; }
    public ProductPicker Picker { get; }
    public IReadOnlyList<Option<AdjustmentStatusDto?>> StatusFilters { get; }
    public IReadOnlyList<Option<AdjustmentReasonDto>> Reasons { get; }

    public ObservableCollection<StockAdjustmentDto> Adjustments { get; } = [];
    public ObservableCollection<BatchDto> BatchChoices { get; } = [];
    public ObservableCollection<AdjustmentLineRow> Lines { get; } = [];

    [ObservableProperty] public partial Option<AdjustmentStatusDto?> StatusFilter { get; set; }
    [ObservableProperty] public partial StockAdjustmentDto? Selected { get; set; }
    [ObservableProperty] public partial string? DecisionNote { get; set; }
    [ObservableProperty] public partial bool IsEditing { get; set; }
    [ObservableProperty] public partial Option<AdjustmentReasonDto>? Reason { get; set; }
    [ObservableProperty] public partial string? Notes { get; set; }
    [ObservableProperty] public partial string? ChosenProduct { get; set; }
    [ObservableProperty] public partial BatchDto? ChosenBatch { get; set; }
    [ObservableProperty] public partial string? ChangeText { get; set; }
    [ObservableProperty] public partial string? StatusMessage { get; set; }

    public bool CanDecideSelected => CanApprove && Selected is { Status: AdjustmentStatusDto.Pending };

    partial void OnSelectedChanged(StockAdjustmentDto? value) => OnPropertyChanged(nameof(CanDecideSelected));

    partial void OnStatusFilterChanged(Option<AdjustmentStatusDto?> value) => _ = RunAsync(LoadListAsync, _loc);

    public Task LoadAsync() => RunAsync(LoadListAsync, _loc);

    /// <summary>Shows one adjustment whatever its status (opened from a notification).</summary>
    public async Task FocusAsync(long id)
    {
        IsEditing = false;
        _focusId = id; // selected when the list has loaded
        if (StatusFilter.Value is not null) StatusFilter = StatusFilters[^1]; // "All": reloads the list
        else await RunAsync(LoadListAsync, _loc);
    }

    private long? _focusId;

    [RelayCommand]
    private Task RefreshAsync() => RunAsync(LoadListAsync, _loc);

    [RelayCommand]
    private Task ApproveAsync() => DecideAsync(approve: true);

    [RelayCommand]
    private Task RejectAsync() => DecideAsync(approve: false);

    private Task DecideAsync(bool approve)
    {
        if (Selected is not { } a) return Task.CompletedTask;
        StatusMessage = null;
        if (!_dialogs.Confirm(string.Format(CultureInfo.CurrentCulture, _loc[approve ? "Inv.ConfirmApprove" : "Inv.ConfirmReject"], a.Number)))
            return Task.CompletedTask;
        return RunAsync(async () =>
        {
            var decided = approve
                ? await _api.ApproveAdjustmentAsync(a.Id, DecisionNote, a.Version)
                : await _api.RejectAdjustmentAsync(a.Id, DecisionNote, a.Version);
            DecisionNote = null;
            await LoadListAsync();
            StatusMessage = string.Format(CultureInfo.CurrentCulture, _loc["Inv.AdjustmentDecided"], decided.Number, _loc[$"Inv.Status.{decided.Status}"]);
        }, _loc);
    }

    [RelayCommand]
    private void New()
    {
        _requestId = Guid.NewGuid();
        Reason = Reasons[0];
        Notes = ChosenProduct = ChangeText = null;
        BatchChoices.Clear();
        Lines.Clear();
        StatusMessage = ErrorMessage = null;
        IsEditing = true;
    }

    [RelayCommand]
    private void CancelEdit() => IsEditing = false;

    private async Task LoadBatchesAsync(ProductListItemDto product)
    {
        await RunAsync(async () =>
        {
            ChosenProduct = $"{product.Code}  {product.NameAr}";
            BatchChoices.Clear();
            foreach (var b in await _api.GetBatchesAsync(product.Id, includeEmpty: true)) BatchChoices.Add(b);
            ChosenBatch = BatchChoices.FirstOrDefault(b => b.QuantityOnHand > 0) ?? BatchChoices.FirstOrDefault();
            if (BatchChoices.Count == 0) ErrorMessage = _loc["Inv.NoBatches"];
        }, _loc);
    }

    [RelayCommand]
    private void AddLine()
    {
        ErrorMessage = null;
        if (ChosenBatch is not { } batch || !int.TryParse(ChangeText?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var change) || change == 0)
        {
            ErrorMessage = _loc["Inv.ChooseBatchAndChange"];
            return;
        }
        if (Lines.Any(l => l.BatchId == batch.Id))
        {
            ErrorMessage = _loc["Inv.BatchAlreadyAdded"];
            return;
        }
        Lines.Add(new AdjustmentLineRow(batch.Id, ChosenProduct ?? "", InvTexts.Batch(batch.BatchNo), InvTexts.ExpiryText(batch.ExpiryDate), batch.QuantityOnHand, change));
        ChangeText = null;
    }

    [RelayCommand]
    private void RemoveLine(AdjustmentLineRow? line)
    {
        if (line is not null) Lines.Remove(line);
    }

    [RelayCommand]
    private Task SaveAsync()
    {
        StatusMessage = null;
        if (Lines.Count == 0 || Reason is null)
        {
            ErrorMessage = _loc["Inv.AddBatches"];
            return Task.CompletedTask;
        }
        return RunAsync(async () =>
        {
            var saved = await _api.RequestAdjustmentAsync(new CreateStockAdjustmentRequest(Reason.Value, Notes,
                [.. Lines.Select(l => new StockAdjustmentLineInput(l.BatchId, l.Change))], _requestId));
            IsEditing = false;
            StatusFilter = StatusFilters[0];
            await LoadListAsync();
            Selected = Adjustments.FirstOrDefault(a => a.Id == saved.Id);
            StatusMessage = string.Format(CultureInfo.CurrentCulture, _loc["Inv.AdjustmentRequested"], saved.Number);
        }, _loc);
    }

    private async Task LoadListAsync()
    {
        var page = await _api.GetAdjustmentsAsync(StatusFilter.Value);
        Adjustments.Clear();
        foreach (var a in page.Items) Adjustments.Add(a);
        if (_focusId is { } focus)
        {
            Selected = Adjustments.FirstOrDefault(a => a.Id == focus);
            _focusId = null;
        }
        OnPropertyChanged(nameof(CanDecideSelected));
    }
}

/// <summary>A value with its display text (combo boxes).</summary>
public sealed record Option<T>(T Value, string Text)
{
    public override string ToString() => Text;
}
