using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.Contracts.Suppliers;
using MedicalTrading.Desktop.Core;

namespace MedicalTrading.Desktop.Modules.Settings;

/// <summary>Settings → Suppliers: remind N days before supplier invoices are due (plan 11 §6, default 3, 0 = only overdue).</summary>
public sealed partial class SupplierSettingsViewModel(SuppliersApi api, LocalizationService loc) : ViewModelBase, ISettingsTab
{
    private int _version;

    public string Title => loc["Settings.Tab.Suppliers"];

    [ObservableProperty] public partial string? ReminderDaysText { get; set; }
    [ObservableProperty] public partial string? StatusMessage { get; set; }

    public Task LoadAsync() => RunAsync(async () => Apply(await api.GetSettingsAsync()), loc);

    [RelayCommand]
    private Task SaveAsync()
    {
        StatusMessage = null;
        if (!int.TryParse(ReminderDaysText?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var days) || days > 365)
        {
            ErrorMessage = loc["Sup.InvalidReminderDays"];
            return Task.CompletedTask;
        }
        return RunAsync(async () =>
        {
            Apply(await api.UpdateSettingsAsync(new SupplierSettingsDto(days, _version)));
            StatusMessage = string.Format(CultureInfo.CurrentCulture, loc["Sup.ReminderSaved"], days);
        }, loc);
    }

    private void Apply(SupplierSettingsDto settings)
    {
        _version = settings.Version;
        ReminderDaysText = settings.DueReminderDays.ToString(CultureInfo.InvariantCulture);
    }
}
