using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MedicalTrading.ApiClient;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Desktop.Core;

namespace MedicalTrading.Desktop.Modules.Settings;

/// <summary>Settings → Inventory: how many days before expiry a batch counts as "expiring soon" (plan 06 I9d).</summary>
public sealed partial class InventorySettingsViewModel(InventoryApi api, AuthSession session, LocalizationService loc, Dialogs dialogs)
    : ViewModelBase, ISettingsTab
{
    private int _version;

    public bool IsAdministrator => session.User?.Roles.Contains(SystemRoles.Administrator) == true;
    public string DeleteWord => loc.IsRightToLeft ? DeleteConfirmation.Arabic : DeleteConfirmation.English;

    [ObservableProperty] public partial string? ResetConfirmationText { get; set; }

    /// <summary>Deletes all inventory data to clear test data (client, 2026-12-15). The server requires a recent backup.</summary>
    [RelayCommand]
    private Task ResetAsync()
    {
        StatusMessage = null;
        if (!dialogs.Confirm(loc["Inv.ResetQuestion"])) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            var result = await api.ResetAsync(ResetConfirmationText ?? "");
            ResetConfirmationText = null;
            StatusMessage = string.Format(CultureInfo.CurrentCulture, loc["Inv.ResetDone"], result.Products, result.Batches, result.Receipts,
                result.Adjustments, result.Categories);
        }, loc);
    }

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
