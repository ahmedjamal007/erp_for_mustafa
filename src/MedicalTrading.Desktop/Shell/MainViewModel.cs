using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using MedicalTrading.ApiClient;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Contracts.Settings;
using MedicalTrading.Desktop.Core;
using MedicalTrading.Desktop.Modules.Inventory;
using MedicalTrading.Desktop.Modules.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace MedicalTrading.Desktop.Shell;

public sealed partial class MainViewModel : ViewModelBase, IDisposable
{
    private static readonly TimeSpan ServerCheckInterval = TimeSpan.FromSeconds(30);

    private readonly SystemApi _systemApi;
    private readonly CompanyApi _companyApi;
    private readonly ExchangeRatesApi _ratesApi;
    private readonly BackupApi _backupApi;
    private readonly AuthSession _session;
    private readonly ApiEndpoint _endpoint;
    private readonly Dialogs _dialogs;
    private readonly LocalizationService _loc;
    private readonly CancellationTokenSource _monitor = new();
    private readonly NavigationItem? _settingsItem;
    private readonly NavigationItem? _inventoryItem;
    private readonly NavigationItem? _administrationItem;
    private readonly NavigationItem? _salesItem;
    private readonly IServiceProvider _services;
    private readonly NotificationsHubClient _hub;

    public MainViewModel(SystemApi systemApi, CompanyApi companyApi, ExchangeRatesApi ratesApi, BackupApi backupApi, AuthSession session,
        ApiEndpoint endpoint, ClientSettings settings, LocalizationService loc, Dialogs dialogs, IServiceProvider services,
        NotificationCenterViewModel notifications, NotificationsHubClient hub)
    {
        _systemApi = systemApi;
        _companyApi = companyApi;
        _ratesApi = ratesApi;
        _backupApi = backupApi;
        _session = session;
        _endpoint = endpoint;
        _dialogs = dialogs;
        _loc = loc;
        _services = services;
        CompanyName = settings.CompanyName;
        Notifications = notifications;
        _hub = hub;
        // Instant delivery (plan 07): the server signals a change, the bell is updated at once.
        hub.Changed += (_, _) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(CheckNotificationsNowAsync);
        notifications.OpenRequested += async (_, row) => await OpenNotificationAsync(row);
        services.GetRequiredService<Modules.Sales.SalesNavigation>().ReturnHandler = async invoiceNo =>
        {
            if (_salesItem is null) return;
            SelectedItem = _salesItem;
            if (CurrentPage is Modules.Sales.SalesPageViewModel sales) await sales.ShowReturnAsync(invoiceNo);
        };
        notifications.Arrived += (_, rows) => NotificationsArrived?.Invoke(this, rows);

        if (session.Has(Permissions.Inventory.View))
            _inventoryItem = new(loc["Nav.Inventory"], "", Permissions.Inventory.View, () => services.GetRequiredService<InventoryPageViewModel>());
        if (Modules.Administration.AdministrationPageViewModel.IsAvailableTo(session))
            _administrationItem = new(loc["Nav.Administration"], "", null, () => services.GetRequiredService<Modules.Administration.AdministrationPageViewModel>());
        if (SettingsPageViewModel.IsAvailableTo(session))
            _settingsItem = new(loc["Nav.Settings"], "", null, () => services.GetRequiredService<SettingsPageViewModel>());

        // The order follows the user's daily work. Each module replaces its placeholder when it is built
        // and gets a RequiredPermission at the same time.
        // One Sales page for the whole session: open invoice tabs survive going to another page and back (a second copy of the
        // same drafts would autosave over each other).
        Modules.Sales.SalesPageViewModel? salesPage = null;
        List<NavigationItem?> items =
        [
            new(loc["Nav.Home"], "", null, () => new HomePageViewModel($"{loc["Home.Welcome"]}, {UserFullName}", loc["Home.Body"])),
            _salesItem = Modules.Sales.SalesPageViewModel.IsAvailableTo(session)
                ? new(loc["Nav.Sales"], "", null, () => salesPage ??= services.GetRequiredService<Modules.Sales.SalesPageViewModel>()) : null,
            _inventoryItem,
            Modules.Customers.CustomersPageViewModel.IsAvailableTo(session)
                ? new(loc["Nav.Customers"], "", null, () => services.GetRequiredService<Modules.Customers.CustomersPageViewModel>()) : null,
            new(loc["Nav.Suppliers"], "", Permissions.Suppliers.View, () => services.GetRequiredService<Modules.Suppliers.SuppliersPageViewModel>()),
            Modules.Treasury.TreasuryPageViewModel.IsAvailableTo(session)
                ? new(loc["Nav.Treasury"], "", null, () => services.GetRequiredService<Modules.Treasury.TreasuryPageViewModel>()) : null,
            Placeholder("Nav.Reports", ""),
            _administrationItem,
            _settingsItem,
        ];
        NavigationItems = [.. items.OfType<NavigationItem>().Where(i => i.RequiredPermission is null || session.Has(i.RequiredPermission))];
        SelectedItem = NavigationItems[0];

        WeakReferenceMessenger.Default.Register<MainViewModel, CompanyProfileChangedMessage>(this,
            static (r, m) => r.ApplyCompany(m.Profile));
        WeakReferenceMessenger.Default.Register<MainViewModel, ExchangeRateChangedMessage>(this,
            static (r, m) => r.ApplyRate(m.Current));
        // The debt alert days changed on any computer: open customer screens reload their alerts (plan 09 §8).
        hub.CustomerAlertsChanged += (_, _) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(
            () => WeakReferenceMessenger.Default.Send(new Modules.Customers.CustomerAlertsChangedMessage()));
        // Real-time stock for the POS (receipts, adjustments, sales on any computer).
        hub.StockChanged += (_, ids) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(
            () => WeakReferenceMessenger.Default.Send(new Modules.Sales.StockChangedMessage(ids)));

        _ = MonitorServerAsync(_monitor.Token);
    }

    public event EventHandler? SignOutRequested;
    public event EventHandler? ChangePasswordRequested;

    /// <summary>New notifications since the last check: the window shows a pop-up.</summary>
    public event EventHandler<IReadOnlyList<NotificationRow>>? NotificationsArrived;

    public NotificationCenterViewModel Notifications { get; }

    public IReadOnlyList<NavigationItem> NavigationItems { get; }

    [ObservableProperty]
    public partial string CompanyName { get; set; }

    public string UserFullName => _session.User?.FullName ?? string.Empty;

    public string UserRoles => string.Join(", ", _session.User?.Roles ?? []);

    public string ServerAddress => _endpoint.BaseUri.ToString();

    public string Version => App.Version;

    [ObservableProperty]
    public partial NavigationItem? SelectedItem { get; set; }

    [ObservableProperty]
    public partial object? CurrentPage { get; set; }

    [ObservableProperty]
    public partial bool IsServerOnline { get; set; } = true;

    /// <summary>Status bar: the SDG price of 1 USD now in effect (null until loaded or when none is set).</summary>
    [ObservableProperty]
    public partial string? RateText { get; set; }

    /// <summary>Status bar: a database restore is running on the Main Computer.</summary>
    [ObservableProperty]
    public partial bool IsUnderMaintenance { get; set; }

    /// <summary>Status bar warning: the rate changes daily and none has been entered today.</summary>
    [ObservableProperty]
    public partial bool IsRateMissingToday { get; set; }

    partial void OnSelectedItemChanged(NavigationItem? value) => CurrentPage = value?.CreatePage();

    /// <summary>
    /// Called once the main window is visible: loads the company name, warns administrators on the Main Computer
    /// when the backup needs attention (plan 01 §8) and, for users who set rates, offers to set today's rate if it
    /// is missing (plan 03 §2). Sales are never blocked.
    /// </summary>
    public async Task OnShownAsync()
    {
        _ = _hub.StartAsync(_monitor.Token);
        try
        {
            ApplyCompany(await _companyApi.GetAsync());

            // Plan 07 §6: items waiting for this user's approval.
            var summary = await Notifications.GetSummaryAsync();
            if (summary.OpenApprovals > 0
                && _dialogs.Confirm(string.Format(System.Globalization.CultureInfo.CurrentCulture, _loc["Notif.SignInApprovals"], summary.OpenApprovals)))
            {
                Notifications.IsOpen = true;
                return;
            }
            if (await CheckPendingInvoicesAsync())
                return;
            if (await CheckBackupAsync())
                return;
            var current = await _ratesApi.GetCurrentAsync();
            ApplyRate(current);
            if (!current.IsSetToday && _session.Has(Permissions.Rates.Manage) && _settingsItem is not null
                && _dialogs.Confirm(_loc["Rates.PromptSetToday"]))
            {
                SelectedItem = _settingsItem;
                (CurrentPage as SettingsPageViewModel)?.ShowRates();
            }
        }
        catch (Exception ex) when (ex is ApiClient.Http.ApiException or ApiClient.Http.ApiConnectionException)
        {
            // The status bar shows the connection state; the next server check retries.
        }
    }

    /// <summary>
    /// Plan 13: when the system is opened, POS users hear about invoices saved as pending before today and may review them at once.
    /// </summary>
    /// <returns>True when the user chose to open Pending invoices.</returns>
    private async Task<bool> CheckPendingInvoicesAsync()
    {
        if (!_session.Has(Permissions.Sales.Pos) || _salesItem is null)
            return false;
        var pending = await _services.GetRequiredService<SalesApi>().GetPendingAsync();
        var today = DateTime.Today;
        var old = pending.Where(p => p.SavedAtUtc.ToLocalTime().Date < today).ToList();
        if (old.Count == 0)
            return false;
        var key = old.Any(p => p.SavedAtUtc.ToLocalTime().Date < today.AddDays(-1)) ? "Pos.Pending.SignInOlder" : "Pos.Pending.SignIn";
        if (!_dialogs.Confirm(string.Format(System.Globalization.CultureInfo.CurrentCulture, _loc[key], old.Count)))
            return false;
        ShowPendingInvoices();
        return true;
    }

    private void ShowPendingInvoices()
    {
        SelectedItem = _salesItem;
        (CurrentPage as Modules.Sales.SalesPageViewModel)?.ShowPending();
    }

    /// <returns>True when the user chose to open the Backup tab.</returns>
    private async Task<bool> CheckBackupAsync()
    {
        if (!_session.Has(Permissions.Administration.Backup) || _settingsItem is null)
            return false;
        var status = await _backupApi.GetStatusAsync();
        if (!status.NeedsAttention || !status.CanManageFromThisComputer || BackupTexts.Problem(status, _loc) is not { } problem)
            return false;
        if (!_dialogs.Confirm(problem + Environment.NewLine + Environment.NewLine + _loc["Backup.OpenNow"]))
            return false;
        SelectedItem = _settingsItem;
        (CurrentPage as SettingsPageViewModel)?.ShowBackup();
        return true;
    }

    private async Task CheckNotificationsNowAsync()
    {
        try { await Notifications.CheckAsync(_monitor.Token); }
        catch (OperationCanceledException) { /* signing out */ }
        catch (Exception ex) when (ex is ApiClient.Http.ApiException or ApiClient.Http.ApiConnectionException) { /* next check */ }
    }

    /// <summary>Opens what a notification is about (plan 07 §2).</summary>
    private async Task OpenNotificationAsync(NotificationRow row)
    {
        switch (row.Type)
        {
            case Contracts.Notifications.NotificationTypeDto.AdjustmentPendingApproval or Contracts.Notifications.NotificationTypeDto.AdjustmentDecided
                when _inventoryItem is not null && row.EntityId is { } id:
                SelectedItem = _inventoryItem;
                if (CurrentPage is InventoryPageViewModel inventory) await inventory.ShowAdjustmentAsync(id);
                break;
            case Contracts.Notifications.NotificationTypeDto.LowStock or Contracts.Notifications.NotificationTypeDto.ExpiringStock
                when _inventoryItem is not null:
                SelectedItem = _inventoryItem;
                (CurrentPage as InventoryPageViewModel)?.ShowReport(row.Type == Contracts.Notifications.NotificationTypeDto.LowStock
                    ? InventoryReportKind.LowStock : InventoryReportKind.Expiring);
                break;
            case Contracts.Notifications.NotificationTypeDto.BackupProblem when _settingsItem is not null:
                SelectedItem = _settingsItem;
                (CurrentPage as SettingsPageViewModel)?.ShowBackup();
                break;
            case Contracts.Notifications.NotificationTypeDto.PendingInvoicesBeforeClosing
                or Contracts.Notifications.NotificationTypeDto.PendingInvoicesFromYesterday when _salesItem is not null:
                ShowPendingInvoices();
                break;
            case Contracts.Notifications.NotificationTypeDto.ExchangeRateNotSet when _settingsItem is not null:
                SelectedItem = _settingsItem;
                (CurrentPage as SettingsPageViewModel)?.ShowRates();
                break;
        }
    }

    [RelayCommand]
    private void SignOut()
    {
        if (_dialogs.Confirm(_loc["Shell.ConfirmSignOut"]))
            SignOutRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void ChangePassword() => ChangePasswordRequested?.Invoke(this, EventArgs.Empty);

    private NavigationItem Placeholder(string titleKey, string glyph) =>
        new(_loc[titleKey], glyph, null, () => new ModulePlaceholderViewModel(_loc[titleKey], glyph, _loc["Placeholder.Body"]));

    private void ApplyCompany(CompanyProfileDto profile)
    {
        if (profile.IsConfigured)
            CompanyName = profile.Name;
    }

    private void ApplyRate(CurrentExchangeRateDto current)
    {
        RateText = current.Rate is { } rate ? Numbers.Rate(rate.SdgPerUsd) : null;
        IsRateMissingToday = !current.IsSetToday;
    }

    private async Task MonitorServerAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(ServerCheckInterval);
        do
        {
            try
            {
                var info = await _systemApi.GetInfoAsync(ct);
                IsServerOnline = info.DatabaseOnline || info.UnderMaintenance; // reachable, just busy restoring
                IsUnderMaintenance = info.UnderMaintenance;
                if (info.DatabaseOnline && _session.IsSignedIn)
                {
                    ApplyRate(await _ratesApi.GetCurrentAsync(ct)); // the rate may be changed from another PC
                    await Notifications.CheckAsync(ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception)
            {
                IsServerOnline = false;
            }
        }
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(true));
    }

    public void Dispose()
    {
        WeakReferenceMessenger.Default.UnregisterAll(this);
        _ = _hub.DisposeAsync().AsTask(); // closes the live connection in the background
        _monitor.Cancel();
        _monitor.Dispose();
    }
}
