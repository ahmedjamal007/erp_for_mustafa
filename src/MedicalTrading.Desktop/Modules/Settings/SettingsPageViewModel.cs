using CommunityToolkit.Mvvm.ComponentModel;
using MedicalTrading.ApiClient;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Contracts.Settings;
using MedicalTrading.Desktop.Core;

namespace MedicalTrading.Desktop.Modules.Settings;

/// <summary>Sent after the company profile is saved (the shell shows the company name).</summary>
public sealed record CompanyProfileChangedMessage(CompanyProfileDto Profile);

/// <summary>Sent after a new exchange rate is set (the status bar shows the current rate).</summary>
public sealed record ExchangeRateChangedMessage(CurrentExchangeRateDto Current);

/// <summary>A tab of the Settings page; loaded from the server the first time it is opened.</summary>
public interface ISettingsTab
{
    string Title { get; }
    Task LoadAsync();
}

/// <summary>Settings (plan 03 §3): one tab per area, each shown only to users with its permission.</summary>
public sealed partial class SettingsPageViewModel : ObservableObject
{
    private readonly HashSet<ISettingsTab> _loaded = [];

    public SettingsPageViewModel(AuthSession session, CompanyProfileViewModel company, ExchangeRatesViewModel rates, BackupViewModel backup,
        InventorySettingsViewModel inventory, CustomerSettingsViewModel customers,
        SupplierSettingsViewModel suppliers)
    {
        var tabs = new List<ISettingsTab>();
        if (session.Has(Permissions.Administration.Settings)) tabs.Add(company);
        if (session.Has(Permissions.Rates.View)) tabs.Add(rates);
        if (session.Has(Permissions.Administration.Backup)) tabs.Add(backup);
        if (session.Has(Permissions.Administration.Settings)) tabs.Add(inventory);
        if (session.Has(Permissions.Administration.Settings)) tabs.Add(customers);
        if (session.Has(Permissions.Administration.Settings)) tabs.Add(suppliers);
        Tabs = tabs;
        Rates = rates;
        Backup = backup;
        SelectedTab = tabs.FirstOrDefault();
    }

    /// <summary>Whether the current user can open any Settings tab (otherwise the page is hidden).</summary>
    public static bool IsAvailableTo(AuthSession session) =>
        session.Has(Permissions.Administration.Settings) || session.Has(Permissions.Rates.View)
        || session.Has(Permissions.Administration.Backup);

    public IReadOnlyList<ISettingsTab> Tabs { get; }

    public ExchangeRatesViewModel Rates { get; }

    public BackupViewModel Backup { get; }

    [ObservableProperty]
    public partial ISettingsTab? SelectedTab { get; set; }

    public void ShowRates()
    {
        if (Tabs.Contains(Rates)) SelectedTab = Rates;
    }

    public void ShowBackup()
    {
        if (Tabs.Contains(Backup)) SelectedTab = Backup;
    }

    partial void OnSelectedTabChanged(ISettingsTab? value)
    {
        if (value is not null && _loaded.Add(value))
            _ = value.LoadAsync();
    }
}
