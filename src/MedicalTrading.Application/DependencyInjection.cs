using MedicalTrading.Application.Common;
using MedicalTrading.Application.Suppliers;
using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Administration;
using MedicalTrading.Application.Backup;
using MedicalTrading.Application.Customers;
using MedicalTrading.Application.Sales;
using MedicalTrading.Application.Treasury;
using MedicalTrading.Application.Identity;
using MedicalTrading.Application.Inventory;
using MedicalTrading.Application.Notifications;
using MedicalTrading.Application.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace MedicalTrading.Application;

public static class DependencyInjection
{
    /// <summary>Registers application services. Each module adds its registrations here.</summary>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddMemoryCache();
        services.AddScoped<IUserAccessService, UserAccessService>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<ICompanyProfileService, CompanyProfileService>();
        services.AddScoped<IExchangeRateService, ExchangeRateService>();

        services.AddScoped<IPermissionChecker, PermissionChecker>();

        // Users & Permissions + Audit log (plan 08)
        services.AddScoped<IUserAdminService, UserAdminService>();
        services.AddScoped<IRoleAdminService, RoleAdminService>();
        services.AddScoped<IAuditQueryService, AuditQueryService>();

        // Notifications (plan 07): other modules raise them through INotificationSink inside their own transaction.
        services.AddScoped<NotificationService>();
        services.AddScoped<INotificationSink>(sp => sp.GetRequiredService<NotificationService>());
        services.AddScoped<INotificationService>(sp => sp.GetRequiredService<NotificationService>());
        services.AddScoped<IDailyAlerts, DailyAlerts>();
        services.AddScoped<Sales.IPendingInvoiceAlerts, Sales.PendingInvoiceAlerts>();

        // Customers (plan 09). CustomerLedger is the one place where customer balances change.
        services.AddScoped<ICustomerService, CustomerService>();
        services.AddScoped<ICustomerLedger, CustomerLedger>();

        // Treasury basics and POS (plan 10). The ledgers are the only places where cash / bank balances change.
        services.AddScoped<ITreasuryLedger, TreasuryLedger>();
        services.AddScoped<ITreasuryService, TreasuryService>();
        services.AddScoped<ISalesService, SalesService>();
        services.AddScoped<Sales.ISalesReturnService, Sales.SalesReturnService>();
        services.AddScoped<ICustomerPaymentService, CustomerPaymentService>();

        // Suppliers & purchases (plan 11).
        services.AddScoped<RateBook>();
        services.AddScoped<ISupplierLedger, SupplierLedger>();
        services.AddScoped<SupplierAccounts>();
        services.AddScoped<ISupplierService, SupplierService>();
        services.AddScoped<IPurchaseService, PurchaseService>();
        services.AddScoped<ISupplierPaymentService, SupplierPaymentService>();

        // Inventory (plan 06). StockLedger is the one place where stock quantities change; POS and purchases will use it too.
        services.AddScoped<InventoryClock>();
        services.AddScoped<NumberSequences>();
        services.AddScoped<StockLedger>();
        services.AddScoped<ICatalogService, CatalogService>();
        services.AddScoped<StockService>();
        services.AddScoped<IStockService>(sp => sp.GetRequiredService<StockService>());
        services.AddScoped<IInventoryReportService, InventoryReportService>();
        services.AddScoped<IOpeningStockImportService, OpeningStockImportService>();
        services.AddScoped<IInventoryPurgeService, InventoryPurgeService>();

        // Backup (plan 01): one coordinator and one maintenance state for the whole API process.
        services.AddSingleton<MaintenanceState>();
        services.AddSingleton<IMaintenanceState>(sp => sp.GetRequiredService<MaintenanceState>());
        services.AddSingleton<BackupCoordinator>();
        services.AddSingleton<IRecentBackupCheck>(sp => sp.GetRequiredService<BackupCoordinator>());
        return services;
    }
}
