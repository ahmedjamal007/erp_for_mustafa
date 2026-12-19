using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Desktop.Core;

namespace MedicalTrading.Desktop.Modules.Suppliers;

/// <summary>
/// "New product" from the purchase invoice (plan 12 §4.4, Q10): Arabic name (required), English name, category, barcode, has expiry,
/// selling price (required), minimum stock. The code is automatic. The saved product is added as a line of the invoice.
/// </summary>
public sealed partial class QuickProductViewModel(InventoryApi api, LocalizationService loc) : ViewModelBase
{
    public ObservableCollection<CategoryDto> Categories { get; } = [];

    [ObservableProperty] public partial string? NameAr { get; set; }
    [ObservableProperty] public partial string? NameEn { get; set; }
    [ObservableProperty] public partial CategoryDto? Category { get; set; }
    [ObservableProperty] public partial string? Barcode { get; set; }
    [ObservableProperty] public partial bool HasExpiry { get; set; } = true;
    [ObservableProperty] public partial string? RetailPriceText { get; set; }
    [ObservableProperty] public partial string? MinStockText { get; set; } = "0";

    /// <summary>The product once saved (the window then closes).</summary>
    public ProductDto? Saved { get; private set; }

    public event EventHandler? Completed;

    public Task LoadAsync() => RunAsync(async () =>
    {
        Categories.Clear();
        foreach (var c in await api.GetCategoriesAsync()) Categories.Add(c);
    }, loc);

    [RelayCommand]
    private Task SaveAsync()
    {
        ErrorMessage = null;
        if (string.IsNullOrWhiteSpace(NameAr))
        {
            ErrorMessage = loc["Pur.NewProduct.NeedName"];
            return Task.CompletedTask;
        }
        if (!Numbers.TryParseDecimal(RetailPriceText, out var price) || price <= 0)
        {
            ErrorMessage = loc["Pur.NewProduct.NeedPrice"];
            return Task.CompletedTask;
        }
        var minText = string.IsNullOrWhiteSpace(MinStockText) ? "0" : MinStockText.Trim();
        if (!int.TryParse(minText, NumberStyles.None, CultureInfo.InvariantCulture, out var minStock))
        {
            ErrorMessage = loc["Inv.InvalidMinStock"];
            return Task.CompletedTask;
        }
        return RunAsync(async () =>
        {
            Saved = await api.SaveProductAsync(null, new SaveProductRequest(Clean(Barcode), NameAr.Trim(), Clean(NameEn), Category?.Id, null,
                price, minStock, null, true, 0, null, HasExpiry));
            Completed?.Invoke(this, EventArgs.Empty);
        }, loc);
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
