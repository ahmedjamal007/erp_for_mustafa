using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using MedicalTrading.ApiClient;
using MedicalTrading.Desktop.Core;
using MedicalTrading.Desktop.Login;
using MedicalTrading.Desktop.Modules.Inventory;
using MedicalTrading.Desktop.Modules.Settings;
using MedicalTrading.Desktop.Shell;
using MedicalTrading.Reporting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace MedicalTrading.Desktop;

/// <summary>
/// Composition root and session flow: Sign in → (forced password change) → Main window →
/// Sign out / session expired → Sign in again.
/// </summary>
public partial class App
{
    private IHost? _host;
    private MainWindow? _mainWindow;
    private bool _returningToLogin;

    public static string Version { get; } =
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";

    private IServiceProvider Services => _host!.Services;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        RegisterGlobalExceptionHandlers();

        _host = BuildHost(e.Args);
        await _host.StartAsync();
        Log.Information("Desktop client {Version} started on {Machine}", Version, Environment.MachineName);

        Services.GetRequiredService<LocalizationService>().Apply(Services.GetRequiredService<ClientSettings>().Language);
        Services.GetRequiredService<AuthSession>().SessionExpired += (_, _) => Dispatcher.BeginInvoke(OnSessionExpired);

        ShowLogin();
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (_host is not null)
        {
            await _host.StopAsync(TimeSpan.FromSeconds(2));
            _host.Dispose();
        }
        await Log.CloseAndFlushAsync();
        base.OnExit(e);
    }

    private static IHost BuildHost(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Configuration.AddJsonFile(ClientSettingsStore.UserSettingsPath, optional: true, reloadOnChange: false);

        var settings = builder.Configuration.GetSection(ClientSettings.SectionName).Get<ClientSettings>() ?? new ClientSettings();

        builder.Services.AddSerilog((_, logger) => logger
            .ReadFrom.Configuration(builder.Configuration)
            .Enrich.FromLogContext()
            .WriteTo.File(
                Path.Combine(ClientSettingsStore.AppDataDirectory, "logs", "desktop-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 30,
                formatProvider: CultureInfo.InvariantCulture));

        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton<ClientSettingsStore>();
        builder.Services.AddSingleton<LocalizationService>();
        builder.Services.AddSingleton<Dialogs>();
        builder.Services.AddSingleton<SessionNotice>();
        builder.Services.AddMedicalTradingApiClient(options =>
        {
            options.BaseUrl = ApiEndpoint.TryParse(settings.ApiBaseUrl, out var uri) ? uri!.ToString() : "http://localhost:5080/";
            options.CertificateThumbprint = settings.CertificateThumbprint;
            options.ClientVersion = Version;
        });
        builder.Services.AddReporting();

        builder.Services.AddTransient<LoginViewModel>().AddTransient<LoginWindow>();
        builder.Services.AddTransient<ServerSettingsViewModel>().AddTransient<ServerSettingsWindow>();
        builder.Services.AddTransient<ChangePasswordViewModel>().AddTransient<ChangePasswordWindow>();
        builder.Services.AddTransient<MainViewModel>().AddTransient<MainWindow>();
        builder.Services.AddTransient<NotificationCenterViewModel>();
        builder.Services.AddTransient<Modules.Customers.CustomersViewModel>().AddTransient<Modules.Customers.CustomerImportViewModel>()
            .AddTransient<Modules.Customers.OverdueCustomersViewModel>().AddTransient<Modules.Customers.CustomerStatementViewModel>()
            .AddTransient<Modules.Customers.CustomerDebtPaymentViewModel>().AddTransient<Modules.Customers.CustomersPageViewModel>();
        builder.Services.AddTransient<VoucherPrinter>();
        builder.Services.AddTransient<Modules.Suppliers.SuppliersListViewModel>().AddTransient<Modules.Suppliers.PurchaseInvoicesViewModel>()
            .AddTransient<Modules.Suppliers.SupplierPayViewModel>().AddTransient<Modules.Suppliers.SupplierPaymentsViewModel>()
            .AddTransient<Modules.Suppliers.SupplierStatementViewModel>().AddTransient<Modules.Suppliers.SupplierImportViewModel>()
            .AddTransient<Modules.Suppliers.SuppliersPageViewModel>();
        builder.Services.AddTransient<Modules.Sales.InvoicePrinter>().AddTransient<Modules.Sales.PosViewModel>()
            .AddTransient<Modules.Sales.SalesInvoicesViewModel>().AddTransient<Modules.Sales.PendingInvoicesViewModel>()
            .AddTransient<Modules.Sales.ReturnsViewModel>().AddTransient<Modules.Sales.SalesPageViewModel>();
        builder.Services.AddSingleton<Modules.Sales.SalesNavigation>();
        builder.Services.AddTransient<Modules.Treasury.CashBoxViewModel>().AddTransient<Modules.Treasury.BankAccountsViewModel>()
            .AddTransient<Modules.Treasury.BanksViewModel>().AddTransient<Modules.Treasury.ChequesViewModel>()
            .AddTransient<Modules.Treasury.OutgoingChequesViewModel>()
            .AddTransient<Modules.Treasury.TreasuryPageViewModel>();
        builder.Services.AddTransient<Modules.Administration.UsersViewModel>().AddTransient<Modules.Administration.RolesViewModel>()
            .AddTransient<Modules.Administration.AuditViewModel>().AddTransient<Modules.Administration.AdministrationPageViewModel>();

        // Modules
        builder.Services.AddTransient<CompanyProfileViewModel>();
        builder.Services.AddTransient<ExchangeRatesViewModel>();
        builder.Services.AddTransient<BackupViewModel>();
        builder.Services.AddTransient<RestoreViewModel>().AddTransient<RestoreWindow>();
        builder.Services.AddTransient<InventorySettingsViewModel>();
        builder.Services.AddTransient<CustomerSettingsViewModel>();
        builder.Services.AddTransient<SupplierSettingsViewModel>();
        builder.Services.AddTransient<SettingsPageViewModel>();
        builder.Services.AddTransient<ProductsViewModel>().AddTransient<CategoriesViewModel>().AddTransient<ReceiptsViewModel>()
            .AddTransient<AdjustmentsViewModel>().AddTransient<MovementCardViewModel>().AddTransient<InventoryReportsViewModel>()
            .AddTransient<OpeningImportViewModel>().AddTransient<InventoryPageViewModel>();

        return builder.Build();
    }

    private void ShowLogin()
    {
        var login = Services.GetRequiredService<LoginWindow>();
        if (login.ShowDialog() != true)
        {
            Shutdown();
            return;
        }

        var session = Services.GetRequiredService<AuthSession>();
        if (session.User?.MustChangePassword == true && !ShowChangePassword(forced: true))
        {
            session.End();
            ShowLogin();
            return;
        }

        ShowMain();
    }

    /// <returns>True if the password was changed.</returns>
    internal bool ShowChangePassword(bool forced, Window? owner = null)
    {
        var window = Services.GetRequiredService<ChangePasswordWindow>();
        window.ViewModel.IsForced = forced;
        if (owner is not null) window.Owner = owner;
        return window.ShowDialog() == true;
    }

    private void ShowMain()
    {
        _mainWindow = Services.GetRequiredService<MainWindow>();
        _mainWindow.ViewModel.SignOutRequested += (_, _) => ReturnToLogin();
        _mainWindow.ViewModel.ChangePasswordRequested += (_, _) => ShowChangePassword(forced: false, owner: _mainWindow);
        _mainWindow.Closed += (_, _) =>
        {
            if (!_returningToLogin) Shutdown(); // user closed the main window: exit the app
        };
        MainWindow = _mainWindow;
        _mainWindow.Show();
    }

    private void ReturnToLogin()
    {
        Services.GetRequiredService<AuthSession>().End();
        _returningToLogin = true;
        _mainWindow?.Close();
        _mainWindow = null;
        _returningToLogin = false;
        ShowLogin();
    }

    private void OnSessionExpired()
    {
        if (_mainWindow is null) return; // already on the sign-in screen
        var notice = Services.GetRequiredService<SessionNotice>().Take();
        Services.GetRequiredService<Dialogs>().Info(notice ?? Services.GetRequiredService<LocalizationService>()["Session.Expired"]);
        ReturnToLogin();
    }

    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error(args.Exception, "Unhandled UI exception");
            ShowUnexpectedError();
            args.Handled = true; // keep the application running
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Fatal(args.ExceptionObject as Exception, "Unhandled exception (terminating: {Terminating})", args.IsTerminating);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error(args.Exception, "Unobserved task exception");
            args.SetObserved();
        };
    }

    private void ShowUnexpectedError()
    {
        var loc = _host?.Services.GetService<LocalizationService>();
        var text = (loc?["Error.Unexpected"] ?? "An unexpected error occurred. Details were saved in the log file:")
            + Environment.NewLine + Path.Combine(ClientSettingsStore.AppDataDirectory, "logs");
        Dispatcher.BeginInvoke(() => MessageBox.Show(text, loc?["Common.Error"] ?? "Error", MessageBoxButton.OK, MessageBoxImage.Error),
            DispatcherPriority.Normal);
    }
}
