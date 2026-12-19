using System.Linq.Expressions;
using MedicalTrading.Application.Abstractions;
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
using MedicalTrading.Infrastructure.Persistence.Auditing;
using MedicalTrading.Infrastructure.Persistence.Conventions;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Infrastructure.Persistence;

public sealed class AppDbContext(
    DbContextOptions<AppDbContext> options,
    ICurrentUser currentUser,
    TimeProvider clock,
    INotificationSignal? notificationSignal = null) : DbContext(options), IApplicationDbContext
{
    private bool _signalPending;
    private readonly HashSet<long> _stockChanged = [];

    /// <summary>Called when the data is committed (see NotificationSignalInterceptor).</summary>
    internal void PublishPendingSignal()
    {
        if (_stockChanged.Count > 0)
        {
            long[] products = [.. _stockChanged];
            _stockChanged.Clear();
            notificationSignal?.StockChanged(products);
        }
        if (!_signalPending) return;
        _signalPending = false;
        notificationSignal?.Changed();
    }

    internal void DiscardPendingSignal()
    {
        _signalPending = false;
        _stockChanged.Clear();
    }

    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<CompanyProfile> CompanyProfiles => Set<CompanyProfile>();
    public DbSet<CompanyPhone> CompanyPhones => Set<CompanyPhone>();
    public DbSet<CompanyLocation> CompanyLocations => Set<CompanyLocation>();
    public DbSet<CompanyLogo> CompanyLogos => Set<CompanyLogo>();
    public DbSet<ExchangeRate> ExchangeRates => Set<ExchangeRate>();
    public DbSet<NumberSequence> NumberSequences => Set<NumberSequence>();
    public DbSet<ProductCategory> ProductCategories => Set<ProductCategory>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductPriceChange> ProductPriceChanges => Set<ProductPriceChange>();
    public DbSet<StockBatch> StockBatches => Set<StockBatch>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<StockReceipt> StockReceipts => Set<StockReceipt>();
    public DbSet<StockReceiptLine> StockReceiptLines => Set<StockReceiptLine>();
    public DbSet<StockAdjustment> StockAdjustments => Set<StockAdjustment>();
    public DbSet<StockAdjustmentLine> StockAdjustmentLines => Set<StockAdjustmentLine>();
    public DbSet<InventorySettings> InventorySettings => Set<InventorySettings>();
    public DbSet<CashBox> CashBoxes => Set<CashBox>();
    public DbSet<BankAccount> BankAccounts => Set<BankAccount>();
    public DbSet<Bank> Banks => Set<Bank>();
    public DbSet<TreasuryMovement> TreasuryMovements => Set<TreasuryMovement>();
    public DbSet<IncomingCheque> IncomingCheques => Set<IncomingCheque>();
    public DbSet<PosDraft> PosDrafts => Set<PosDraft>();
    public DbSet<PosDraftLine> PosDraftLines => Set<PosDraftLine>();
    public DbSet<PosDraftPayment> PosDraftPayments => Set<PosDraftPayment>();
    public DbSet<SalesInvoice> SalesInvoices => Set<SalesInvoice>();
    public DbSet<SalesInvoiceLine> SalesInvoiceLines => Set<SalesInvoiceLine>();
    public DbSet<SalesReturn> SalesReturns => Set<SalesReturn>();
    public DbSet<SalesReturnLine> SalesReturnLines => Set<SalesReturnLine>();
    public DbSet<SalesInvoicePayment> SalesInvoicePayments => Set<SalesInvoicePayment>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<CustomerLedgerEntry> CustomerLedgerEntries => Set<CustomerLedgerEntry>();
    public DbSet<CustomerSettings> CustomerSettings => Set<CustomerSettings>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<SupplierSettings> SupplierSettings => Set<SupplierSettings>();
    public DbSet<SupplierLedgerEntry> SupplierLedgerEntries => Set<SupplierLedgerEntry>();
    public DbSet<PurchaseInvoice> PurchaseInvoices => Set<PurchaseInvoice>();
    public DbSet<PurchaseInvoiceLine> PurchaseInvoiceLines => Set<PurchaseInvoiceLine>();
    public DbSet<PurchaseAttachment> PurchaseAttachments => Set<PurchaseAttachment>();
    public DbSet<SupplierPayment> SupplierPayments => Set<SupplierPayment>();
    public DbSet<SupplierPaymentPart> SupplierPaymentParts => Set<SupplierPaymentPart>();
    public DbSet<SupplierPaymentAllocation> SupplierPaymentAllocations => Set<SupplierPaymentAllocation>();
    public DbSet<OutgoingCheque> OutgoingCheques => Set<OutgoingCheque>();
    public DbSet<CustomerPayment> CustomerPayments => Set<CustomerPayment>();
    public DbSet<CustomerPaymentPart> CustomerPaymentParts => Set<CustomerPaymentPart>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<NotificationRead> NotificationReads => Set<NotificationRead>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Money and quantities: 18 digits, 4 decimals unless a configuration says otherwise.
        configurationBuilder.Properties<decimal>().HavePrecision(18, 4);
        // Short text by default; long text must be declared explicitly (avoids un-indexable LONGTEXT).
        configurationBuilder.Properties<string>().HaveMaxLength(256);
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        // Calendar dates (expiry, document dates): MySQL DATE.
        configurationBuilder.Properties<DateOnly>().HaveConversion<DateOnlyConverter>().HaveColumnType("date");
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            var clr = entityType.ClrType;

            if (typeof(AuditableEntity).IsAssignableFrom(clr))
                modelBuilder.Entity(clr).Property(nameof(AuditableEntity.Version)).IsConcurrencyToken();

            if (typeof(ISoftDeletable).IsAssignableFrom(clr) && entityType.BaseType is null)
            {
                // e => !e.IsDeleted
                var e = Expression.Parameter(clr, "e");
                var filter = Expression.Lambda(
                    Expression.Not(Expression.Property(e, nameof(ISoftDeletable.IsDeleted))), e);
                modelBuilder.Entity(clr).HasQueryFilter(filter);
            }
        }

        SnakeCaseNaming.Apply(modelBuilder);
    }

    /// <summary>
    /// Stamps audit fields and writes audit rows in the SAME transaction as the data change:
    /// either both are saved or neither is.
    /// </summary>
    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        if (notificationSignal is not null
            && ChangeTracker.Entries<Notification>().Any(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
            _signalPending = true;
        // Every stock change is a stock movement row: POS screens showing these products are told after the commit.
        if (notificationSignal is not null)
            foreach (var movement in ChangeTracker.Entries<StockMovement>().Where(e => e.State == EntityState.Added))
                _stockChanged.Add(movement.Entity.ProductId);
        try
        {
            return await SaveWithAuditAsync(acceptAllChangesOnSuccess, cancellationToken);
        }
        finally
        {
            // Saved without an outer transaction: it is committed now. Otherwise the commit interceptor sends it.
            if (Database.CurrentTransaction is null) PublishPendingSignal();
        }
    }

    private async Task<int> SaveWithAuditAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken)
    {
        var pending = AuditTrail.Prepare(ChangeTracker, currentUser, clock.GetUtcNow().UtcDateTime);
        if (pending.Count == 0)
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);

        var ownTransaction = Database.CurrentTransaction is null && Database.IsRelational()
            ? await Database.BeginTransactionAsync(cancellationToken)
            : null;
        try
        {
            var result = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
            AuditLogs.AddRange(AuditTrail.Complete(pending));
            await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
            if (ownTransaction is not null)
                await ownTransaction.CommitAsync(cancellationToken);
            return result;
        }
        finally
        {
            if (ownTransaction is not null)
                await ownTransaction.DisposeAsync();
        }
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess) =>
        SaveChangesAsync(acceptAllChangesOnSuccess).GetAwaiter().GetResult();
}
