using MedicalTrading.Domain.Auditing;
using MedicalTrading.Domain.Common;
using MedicalTrading.Domain.Customers;
using MedicalTrading.Domain.Identity;
using MedicalTrading.Domain.Inventory;
using MedicalTrading.Domain.Notifications;
using MedicalTrading.Domain.Sales;
using MedicalTrading.Domain.Treasury;
using MedicalTrading.Domain.Settings;
using MedicalTrading.Domain.Suppliers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace MedicalTrading.Application.Abstractions;

/// <summary>
/// The unit of work used by application services. One database and one context for all
/// modules: a sale must update stock, the customer balance and the treasury in ONE transaction.
/// Each module adds its DbSets here as it is built.
/// </summary>
public interface IApplicationDbContext
{
    DbSet<User> Users { get; }
    DbSet<Role> Roles { get; }
    DbSet<UserRole> UserRoles { get; }
    DbSet<RolePermission> RolePermissions { get; }
    DbSet<AuditLog> AuditLogs { get; }

    // Settings
    DbSet<CompanyProfile> CompanyProfiles { get; }
    DbSet<CompanyPhone> CompanyPhones { get; }
    DbSet<CompanyLocation> CompanyLocations { get; }
    DbSet<CompanyLogo> CompanyLogos { get; }
    DbSet<ExchangeRate> ExchangeRates { get; }

    // Common
    DbSet<NumberSequence> NumberSequences { get; }

    // Inventory
    DbSet<ProductCategory> ProductCategories { get; }
    DbSet<Product> Products { get; }
    DbSet<ProductPriceChange> ProductPriceChanges { get; }
    DbSet<StockBatch> StockBatches { get; }
    DbSet<StockMovement> StockMovements { get; }
    DbSet<StockReceipt> StockReceipts { get; }
    DbSet<StockReceiptLine> StockReceiptLines { get; }
    DbSet<StockAdjustment> StockAdjustments { get; }
    DbSet<StockAdjustmentLine> StockAdjustmentLines { get; }
    DbSet<InventorySettings> InventorySettings { get; }

    // Treasury (plan 10 §2)
    DbSet<CashBox> CashBoxes { get; }
    DbSet<BankAccount> BankAccounts { get; }
    DbSet<Bank> Banks { get; }
    DbSet<TreasuryMovement> TreasuryMovements { get; }
    DbSet<IncomingCheque> IncomingCheques { get; }

    // Sales (plan 10)
    DbSet<PosDraft> PosDrafts { get; }
    DbSet<PosDraftLine> PosDraftLines { get; }
    DbSet<PosDraftPayment> PosDraftPayments { get; }
    DbSet<SalesInvoice> SalesInvoices { get; }
    DbSet<SalesInvoiceLine> SalesInvoiceLines { get; }
    DbSet<SalesReturn> SalesReturns { get; }
    DbSet<SalesReturnLine> SalesReturnLines { get; }
    DbSet<SalesInvoicePayment> SalesInvoicePayments { get; }

    // Customers
    DbSet<Customer> Customers { get; }
    DbSet<CustomerLedgerEntry> CustomerLedgerEntries { get; }
    DbSet<CustomerSettings> CustomerSettings { get; }
    DbSet<Supplier> Suppliers { get; }
    DbSet<SupplierSettings> SupplierSettings { get; }
    DbSet<SupplierLedgerEntry> SupplierLedgerEntries { get; }
    DbSet<PurchaseInvoice> PurchaseInvoices { get; }
    DbSet<PurchaseInvoiceLine> PurchaseInvoiceLines { get; }
    DbSet<PurchaseAttachment> PurchaseAttachments { get; }
    DbSet<SupplierPayment> SupplierPayments { get; }
    DbSet<SupplierPaymentPart> SupplierPaymentParts { get; }
    DbSet<SupplierPaymentAllocation> SupplierPaymentAllocations { get; }
    DbSet<OutgoingCheque> OutgoingCheques { get; }
    DbSet<CustomerPayment> CustomerPayments { get; }
    DbSet<CustomerPaymentPart> CustomerPaymentParts { get; }

    // Notifications
    DbSet<Notification> Notifications { get; }
    DbSet<NotificationRead> NotificationReads { get; }

    /// <summary>For explicit transactions (BeginTransactionAsync) in multi-step operations.</summary>
    DatabaseFacade Database { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
