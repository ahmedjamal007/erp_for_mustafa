using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.Contracts.Customers;
using MedicalTrading.Desktop.Core;
using MedicalTrading.Desktop.Modules.Customers;

namespace MedicalTrading.Desktop.Modules.Settings;

/// <summary>Settings → Customers: "Debt alert after (N) days" (plan 09 §8, D3: default 30, 0 = off).</summary>
public sealed partial class CustomerSettingsViewModel(CustomersApi api, LocalizationService loc) : ViewModelBase, ISettingsTab
{
    private int _version;

    public string Title => loc["Settings.Tab.Customers"];

    [ObservableProperty] public partial string? DebtAlertDaysText { get; set; }
    [ObservableProperty] public partial string? StatusMessage { get; set; }

    public Task LoadAsync() => RunAsync(async () => Apply(await api.GetSettingsAsync()), loc);

    [RelayCommand]
    private Task SaveAsync()
    {
        StatusMessage = null;
        if (!int.TryParse(DebtAlertDaysText?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var days) || days > 3650)
        {
            ErrorMessage = loc["Cust.InvalidAlertDays"];
            return Task.CompletedTask;
        }
        return RunAsync(async () =>
        {
            Apply(await api.UpdateSettingsAsync(new CustomerSettingsDto(days, _version)));
            // Other computers are told by the server; this one reloads at once as well.
            WeakReferenceMessenger.Default.Send(new CustomerAlertsChangedMessage());
            StatusMessage = days == 0 ? loc["Cust.AlertOffSaved"] : string.Format(CultureInfo.CurrentCulture, loc["Cust.AlertSaved"], days);
        }, loc);
    }

    private void Apply(CustomerSettingsDto settings)
    {
        _version = settings.Version;
        DebtAlertDaysText = settings.DebtAlertDays.ToString(CultureInfo.InvariantCulture);
    }
}
