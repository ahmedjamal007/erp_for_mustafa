using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MedicalTrading.ApiClient;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.ApiClient.Http;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Desktop.Core;

namespace MedicalTrading.Desktop.Modules.Inventory;

/// <summary>A tab of the Inventory page; loaded the first time it is opened.</summary>
public interface IInventoryTab
{
    string Title { get; }
    Task LoadAsync();
}

/// <summary>Inventory (plan 06 §8): one tab per area, each shown only to users with its permission.</summary>
public sealed partial class InventoryPageViewModel : ObservableObject
{
    private readonly HashSet<IInventoryTab> _loaded = [];

    public InventoryPageViewModel(AuthSession session, ProductsViewModel products, CategoriesViewModel categories,
        ReceiptsViewModel receipts, AdjustmentsViewModel adjustments, MovementCardViewModel movements,
        InventoryReportsViewModel reports, OpeningImportViewModel import)
    {
        _adjustments = adjustments;
        _reports = reports;
        List<IInventoryTab> tabs = [products, categories, receipts, adjustments, movements, reports];
        if (session.Has(Permissions.Inventory.ReceiptsCreate)) tabs.Add(import);
        Tabs = tabs;
        SelectedTab = tabs[0];
    }

    private readonly AdjustmentsViewModel _adjustments;
    private readonly InventoryReportsViewModel _reports;

    public IReadOnlyList<IInventoryTab> Tabs { get; }

    /// <summary>Opens an adjustment (from a notification).</summary>
    public async Task ShowAdjustmentAsync(long id)
    {
        _loaded.Add(_adjustments); // FocusAsync loads it
        SelectedTab = _adjustments;
        await _adjustments.FocusAsync(id);
    }

    /// <summary>Opens a report (from a notification).</summary>
    public void ShowReport(InventoryReportKind kind)
    {
        SelectedTab = _reports;
        _reports.Kind = _reports.Kinds.First(k => k.Value == kind);
    }

    [ObservableProperty]
    public partial IInventoryTab? SelectedTab { get; set; }

    partial void OnSelectedTabChanged(IInventoryTab? value)
    {
        if (value is not null && _loaded.Add(value))
            _ = value.LoadAsync();
    }
}

/// <summary>Display texts for inventory values.</summary>
public static class InvTexts
{
    public static string Date(DateOnly? date) => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";

    public static string Batch(string batchNo) => batchNo.Length == 0 ? "-" : batchNo;

    /// <summary>An expiry date, or "-" for products without one.</summary>
    public static string ExpiryText(DateOnly? date) => date is null ? "-" : Date(date);

    public static string Expiry(ExpiryStateDto state, LocalizationService loc) => state == ExpiryStateDto.Ok ? "" : loc[$"Inv.Expiry.{state}"];

    public static DateOnly? ToDate(DateTime? value) => value is { } d ? DateOnly.FromDateTime(d) : null;
}

/// <summary>Finds a product by name, code or barcode. A scanned barcode with one exact match is chosen at once.</summary>
public sealed partial class ProductPicker(InventoryApi api, LocalizationService loc) : ObservableObject
{
    public ObservableCollection<ProductListItemDto> Results { get; } = [];

    /// <summary>Raised when the user picks a product (double-click, Enter, Add, or an exact scan).</summary>
    public event EventHandler<ProductListItemDto>? Chosen;

    [ObservableProperty]
    public partial string? Search { get; set; }

    [ObservableProperty]
    public partial ProductListItemDto? Selected { get; set; }

    [ObservableProperty]
    public partial string? Error { get; set; }

    [RelayCommand]
    private async Task FindAsync()
    {
        Error = null;
        try
        {
            var page = await api.SearchProductsAsync(new ProductQuery { Search = Search, PageSize = 30 });
            Results.Clear();
            foreach (var p in page.Items) Results.Add(p);
            var text = Search?.Trim();
            var exact = page.Items.Where(p => p.Barcode == text || p.Code == text).ToList();
            if (exact.Count == 1)
            {
                Chosen?.Invoke(this, exact[0]);
                Search = null;
                Results.Clear();
                return;
            }
            Selected = Results.FirstOrDefault();
            if (Results.Count == 0) Error = loc["Inv.NoProductFound"];
        }
        catch (ApiConnectionException ex) { Error = string.Format(CultureInfo.CurrentCulture, loc["Error.Connection"], ex.Server); }
        catch (ApiException ex) { Error = ex.Message; }
    }

    [RelayCommand]
    private void Choose()
    {
        if (Selected is { } product) Chosen?.Invoke(this, product);
    }
}
