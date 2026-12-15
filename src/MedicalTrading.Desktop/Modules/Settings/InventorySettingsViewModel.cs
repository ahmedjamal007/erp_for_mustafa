using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Desktop.Core;

namespace MedicalTrading.Desktop.Modules.Settings;

/// <summary>Settings → Inventory: how many days before expiry a batch counts as "expiring soon" (plan 06 I9d).</summary>
public sealed partial class InventorySettingsViewModel(InventoryApi api, LocalizationService loc) : ViewModelBase, ISettingsTab
{
    private int _version;

    public string Title => loc["Settings.Tab.Inventory"];

    [ObservableProperty] public partial string? ExpiryWarningDaysText { get; set; }
    [ObservableProperty] public partial string? StatusMessage { get; set; }

    public Task LoadAsync() => RunAsync(async () => Apply(await api.GetSettingsAsync()), loc);

    [RelayCommand]
    private Task SaveAsync()
    {
        StatusMessage = null;
        if (!int.TryParse(ExpiryWarningDaysText?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var days) || days > 730)
        {
            ErrorMessage = loc["Inv.InvalidWarningDays"];
            return Task.CompletedTask;
        }
        return RunAsync(async () =>
        {
            Apply(await api.UpdateSettingsAsync(new InventorySettingsDto(days, _version)));
            StatusMessage = loc["Inv.SettingsSaved"];
        }, loc);
    }

    private void Apply(InventorySettingsDto settings)
    {
        _version = settings.Version;
        ExpiryWarningDaysText = settings.ExpiryWarningDays.ToString(CultureInfo.InvariantCulture);
    }
}
