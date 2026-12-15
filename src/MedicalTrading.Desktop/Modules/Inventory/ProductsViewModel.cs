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

public sealed record BatchRow(string BatchNo, string Expiry, int Quantity, string? Cost, string State, ExpiryStateDto ExpiryState);

public sealed record PriceChangeRow(string When, string OldPrice, string NewPrice, string? Reason, string? By);

/// <summary>Products tab: search list on the left, details / editor, batches and price history on the right.</summary>
public sealed partial class ProductsViewModel(InventoryApi api, AuthSession session, LocalizationService loc) : ViewModelBase, IInventoryTab
{
    private long? _editId;
    private int _version;
    private decimal _loadedPrice;

    public string Title => loc["Inv.Tab.Products"];
    public bool CanManage => session.Has(Permissions.Inventory.ProductsManage);
    public bool SeeCosts => session.Has(Permissions.Inventory.CostsView);
    public bool IsAdministrator => session.User?.Roles.Contains(SystemRoles.Administrator) == true;
    public string DeleteWord => loc.IsRightToLeft ? DeleteConfirmation.Arabic : DeleteConfirmation.English;

    private List<ProductListItemDto> _toDelete = [];

    // Delete selected products (administrators; client, 2026-12-15).
    [ObservableProperty] public partial bool ShowDeletePanel { get; set; }
    [ObservableProperty] public partial string? DeleteQuestion { get; set; }
    [ObservableProperty] public partial string? DeleteConfirmationText { get; set; }

    [RelayCommand]
    private void StartDelete(System.Collections.IList? selected)
    {
        _toDelete = selected?.OfType<ProductListItemDto>().ToList() ?? [];
        if (_toDelete.Count == 0)
        {
            ErrorMessage = loc["Inv.SelectToDelete"];
            return;
        }
        ErrorMessage = StatusMessage = null;
        DeleteConfirmationText = null;
        var names = string.Join("، ", _toDelete.Take(5).Select(p => p.NameAr)) + (_toDelete.Count > 5 ? " …" : "");
        DeleteQuestion = string.Format(CultureInfo.CurrentCulture, loc["Inv.DeleteQuestion"], _toDelete.Count, names);
        ShowDeletePanel = true;
    }

    [RelayCommand]
    private void CancelDelete() => ShowDeletePanel = false;

    [RelayCommand]
    private Task ConfirmDeleteAsync() => RunAsync(async () =>
    {
        var result = await api.DeleteProductsAsync([.. _toDelete.Select(p => p.Id)], DeleteConfirmationText ?? "");
        ShowDeletePanel = false;
        HasProduct = false;
        SelectedProduct = null;
        await SearchCoreAsync();
        StatusMessage = string.Format(CultureInfo.CurrentCulture, loc["Inv.Deleted"], result.Products, result.Batches, result.Movements);
    }, loc);

    public ObservableCollection<ProductListItemDto> Products { get; } = [];
    public ObservableCollection<CategoryDto> Categories { get; } = [];
    public ObservableCollection<BatchRow> Batches { get; } = [];
    public ObservableCollection<PriceChangeRow> PriceHistory { get; } = [];

    [ObservableProperty] public partial string? Search { get; set; }
    [ObservableProperty] public partial bool IncludeInactive { get; set; }
    [ObservableProperty] public partial ProductListItemDto? SelectedProduct { get; set; }
    [ObservableProperty] public partial string? TotalText { get; set; }

    // editor
    [ObservableProperty] public partial bool HasProduct { get; set; }
    [ObservableProperty] public partial string? Code { get; set; }
    [ObservableProperty] public partial string? Barcode { get; set; }
    [ObservableProperty] public partial string? NameAr { get; set; }
    [ObservableProperty] public partial string? NameEn { get; set; }
    [ObservableProperty] public partial CategoryDto? Category { get; set; }
    [ObservableProperty] public partial string? Manufacturer { get; set; }
    [ObservableProperty] public partial string? RetailPriceText { get; set; }
    [ObservableProperty] public partial string? MinStockText { get; set; }
    [ObservableProperty] public partial string? Notes { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; } = true;
    [ObservableProperty] public partial bool HasExpiry { get; set; } = true;
    [ObservableProperty] public partial string? PriceChangeReason { get; set; }
    [ObservableProperty] public partial string? QuantityText { get; set; }
    [ObservableProperty] public partial string? StatusMessage { get; set; }

    /// <summary>Shown when editing an existing product and the price was changed.</summary>
    public bool ShowPriceReason => _editId is not null && Numbers.TryParseDecimal(RetailPriceText, out var p) && p != _loadedPrice;

    partial void OnRetailPriceTextChanged(string? value) => OnPropertyChanged(nameof(ShowPriceReason));

    public Task LoadAsync() => RunAsync(async () =>
    {
        await LoadCategoriesAsync();
        await SearchCoreAsync();
    }, loc);

    [RelayCommand]
    private Task FindAsync() => RunAsync(SearchCoreAsync, loc);

    partial void OnSelectedProductChanged(ProductListItemDto? value)
    {
        if (value is not null) _ = RunAsync(() => ShowAsync(value.Id), loc);
    }

    [RelayCommand]
    private void New()
    {
        SelectedProduct = null;
        _editId = null;
        _version = 0;
        _loadedPrice = 0;
        Code = loc["Inv.NewCode"];
        Barcode = NameAr = NameEn = Manufacturer = Notes = PriceChangeReason = null;
        Category = null;
        RetailPriceText = MinStockText = "0";
        IsActive = true;
        HasExpiry = true;
        QuantityText = null;
        Batches.Clear();
        PriceHistory.Clear();
        HasProduct = true;
        StatusMessage = null;
        OnPropertyChanged(nameof(ShowPriceReason));
    }

    [RelayCommand]
    private Task SaveAsync()
    {
        StatusMessage = null;
        if (!Numbers.TryParseDecimal(RetailPriceText, out var price) || price < 0)
        {
            ErrorMessage = loc["Inv.InvalidPrice"];
            return Task.CompletedTask;
        }
        if (!int.TryParse(MinStockText?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var minStock) || minStock < 0)
        {
            ErrorMessage = loc["Inv.InvalidMinStock"];
            return Task.CompletedTask;
        }
        return RunAsync(async () =>
        {
            var saved = await api.SaveProductAsync(_editId, new SaveProductRequest(Barcode, NameAr ?? "", NameEn, Category?.Id, Manufacturer,
                price, minStock, Notes, IsActive, _version, PriceChangeReason, HasExpiry));
            await SearchCoreAsync();
            await ShowAsync(saved.Id);
            StatusMessage = string.Format(CultureInfo.CurrentCulture, loc["Inv.ProductSaved"], saved.Code);
        }, loc);
    }

    private async Task SearchCoreAsync()
    {
        var page = await api.SearchProductsAsync(new ProductQuery { Search = Search, IncludeInactive = IncludeInactive, PageSize = 500 });
        Products.Clear();
        foreach (var p in page.Items) Products.Add(p);
        TotalText = string.Format(CultureInfo.CurrentCulture, loc["Inv.ProductsCount"], page.Items.Count, page.TotalCount);
    }

    private async Task LoadCategoriesAsync()
    {
        Categories.Clear();
        foreach (var c in await api.GetCategoriesAsync(includeInactive: true)) Categories.Add(c);
    }

    private async Task ShowAsync(long id)
    {
        var p = await api.GetProductAsync(id);
        _editId = p.Id;
        _version = p.Version;
        _loadedPrice = p.RetailPriceSdg;
        Code = p.Code;
        Barcode = p.Barcode;
        NameAr = p.NameAr;
        NameEn = p.NameEn;
        if (p.CategoryId is not null && Categories.All(c => c.Id != p.CategoryId)) await LoadCategoriesAsync();
        Category = Categories.FirstOrDefault(c => c.Id == p.CategoryId);
        Manufacturer = p.Manufacturer;
        RetailPriceText = Numbers.Money(p.RetailPriceSdg);
        MinStockText = p.MinStockQty.ToString(CultureInfo.InvariantCulture);
        Notes = p.Notes;
        IsActive = p.IsActive;
        HasExpiry = p.HasExpiry;
        PriceChangeReason = null;
        QuantityText = p.QuantityOnHand.ToString("#,##0", CultureInfo.InvariantCulture);
        HasProduct = true;
        OnPropertyChanged(nameof(ShowPriceReason));

        Batches.Clear();
        foreach (var b in await api.GetBatchesAsync(id, includeEmpty: false))
            Batches.Add(new BatchRow(InvTexts.Batch(b.BatchNo), InvTexts.ExpiryText(b.ExpiryDate), b.QuantityOnHand,
                b.UnitCostSdg is { } c ? Numbers.Money(c) : null, InvTexts.Expiry(b.ExpiryState, loc), b.ExpiryState));
        PriceHistory.Clear();
        foreach (var h in await api.GetPriceHistoryAsync(id))
            PriceHistory.Add(new PriceChangeRow(h.ChangedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                Numbers.Money(h.OldPriceSdg), Numbers.Money(h.NewPriceSdg), h.Reason, h.ChangedBy));
    }
}

/// <summary>Categories tab: one level of product groups (plan 06 §9 I4).</summary>
public sealed partial class CategoriesViewModel(InventoryApi api, AuthSession session, LocalizationService loc) : ViewModelBase, IInventoryTab
{
    private long? _editId;
    private int _version;

    public string Title => loc["Inv.Tab.Categories"];
    public bool CanManage => session.Has(Permissions.Inventory.ProductsManage);
    public ObservableCollection<CategoryDto> Categories { get; } = [];

    [ObservableProperty] public partial CategoryDto? Selected { get; set; }
    [ObservableProperty] public partial string? NameAr { get; set; }
    [ObservableProperty] public partial string? NameEn { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; } = true;
    [ObservableProperty] public partial string? StatusMessage { get; set; }

    public Task LoadAsync() => RunAsync(ReloadAsync, loc);

    partial void OnSelectedChanged(CategoryDto? value)
    {
        if (value is null) return;
        _editId = value.Id;
        _version = value.Version;
        NameAr = value.NameAr;
        NameEn = value.NameEn;
        IsActive = value.IsActive;
    }

    [RelayCommand]
    private void New()
    {
        Selected = null;
        _editId = null;
        _version = 0;
        NameAr = NameEn = null;
        IsActive = true;
        StatusMessage = null;
    }

    [RelayCommand]
    private Task SaveAsync() => RunAsync(async () =>
    {
        StatusMessage = null;
        var saved = await api.SaveCategoryAsync(_editId, new SaveCategoryRequest(NameAr ?? "", NameEn, IsActive, _version));
        await ReloadAsync();
        Selected = Categories.FirstOrDefault(c => c.Id == saved.Id);
        StatusMessage = loc["Inv.CategorySaved"];
    }, loc);

    private async Task ReloadAsync()
    {
        Categories.Clear();
        foreach (var c in await api.GetCategoriesAsync(includeInactive: true)) Categories.Add(c);
    }
}
