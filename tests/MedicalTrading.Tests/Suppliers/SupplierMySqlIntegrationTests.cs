using MedicalTrading.Application.Common;
using MedicalTrading.Application.Customers;
using MedicalTrading.Application.Inventory;
using MedicalTrading.Application.Suppliers;
using MedicalTrading.Application.Treasury;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Contracts.Suppliers;
using MedicalTrading.Contracts.Treasury;
using MedicalTrading.Domain.Settings;
using MedicalTrading.Domain.Treasury;
using MedicalTrading.Infrastructure.Persistence;
using MedicalTrading.Tests.Inventory;
using MedicalTrading.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using MySql.Data.MySqlClient;

namespace MedicalTrading.Tests.Suppliers;

/// <summary>
/// Suppliers and payments on real MySQL (plan 11 §11): role grants, row locks under concurrent payments, request ids sent twice at
/// once, and a large attachment. Opt-in: MT_BACKUP_IT_CONNECTION; uses the scratch database &lt;db&gt;_verify.
/// </summary>
[Collection(MySqlVerifyDatabase.Name)]
public sealed class SupplierMySqlIntegrationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Scope(string connection) : IAsyncDisposable
    {
        private static readonly FakeClock Clock = new(DateTime.UtcNow) { Zone = TimeZoneInfo.Local };
        private readonly MemoryCache _cache = new(new MemoryCacheOptions());
        private readonly TestUser _user = new(null, "it");

        public AppDbContext Db { get; } = new(new DbContextOptionsBuilder<AppDbContext>()
            .UseMySQL(connection, m => m.MigrationsHistoryTable("__ef_migrations_history")).Options, new TestUser(null, "it"), Clock);

        public FakePermissions Permissions { get; } = new() { IsAdministrator = true };

        private SupplierAccounts Accounts(DbLocks locks, RateBook rates) =>
            new(Db, locks, new SupplierLedger(Db, locks, _user, Clock), new TreasuryLedger(Db, locks, _user, Clock), _user, rates);

        public PurchaseService Purchases()
        {
            var locks = new DbLocks(Db);
            var rates = new RateBook(Db, Clock);
            return new PurchaseService(Db, locks, _user, Permissions, new SupplierLedger(Db, locks, _user, Clock), Accounts(locks, rates), rates, Clock);
        }

        public SupplierService Suppliers() => new(Db, new DbLocks(Db), new RateBook(Db, Clock), Purchases(), _cache);

        public SupplierPaymentService Payments()
        {
            var locks = new DbLocks(Db);
            var rates = new RateBook(Db, Clock);
            return new SupplierPaymentService(Db, locks, Permissions, Accounts(locks, rates), rates);
        }

        public CatalogService Catalog()
        {
            var locks = new DbLocks(Db);
            return new CatalogService(Db, locks, new NumberSequences(Db, locks), Permissions, new InventoryClock(Db, Clock));
        }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            _cache.Dispose();
        }
    }

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    [Fact]
    public async Task Concurrent_payments_and_repeated_requests_keep_the_supplier_account_exact()
    {
        var baseConnection = Environment.GetEnvironmentVariable("MT_BACKUP_IT_CONNECTION");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(baseConnection), "Set MT_BACKUP_IT_CONNECTION to run against MySQL.");
        var builder = new MySqlConnectionStringBuilder(baseConnection);
        builder.Database += "_verify";
        var connection = builder.ConnectionString;

        long supplierId, productId, invoiceA, invoiceB;
        await using (var setup = new Scope(connection))
        {
            await setup.Db.Database.EnsureDeletedAsync(Ct);
            await setup.Db.Database.MigrateAsync(Ct);

            // Plan 11 §9: the ready-made roles get the new permissions.
            var roles = await setup.Db.Roles.Include(r => r.Permissions).ToDictionaryAsync(r => r.NormalizedName, Ct);
            string[] Of(string role, string prefix) =>
                [.. roles[role].Permissions.Select(p => p.Permission).Where(p => p.StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal)];
            Assert.Equal(["purchases.invoices.create", "purchases.invoices.edit"], Of("MANAGER", "purchases."));
            Assert.Equal(["suppliers.manage", "suppliers.view"], Of("STOREKEEPER", "suppliers."));
            Assert.Equal(["purchases.invoices.create"], Of("STOREKEEPER", "purchases."));
            Assert.Equal(["suppliers.manage", "suppliers.pay", "suppliers.statement", "suppliers.view"], Of("ACCOUNTANT", "suppliers."));
            Assert.Equal(["customers.payments.receive"], Of("CASHIER", "customers.payments"));
            Assert.Equal(3, (await setup.Db.SupplierSettings.SingleAsync(Ct)).DueReminderDays);

            setup.Db.CashBoxes.AddRange(new CashBox { Id = CashBox.MainId, Name = "Main", Balance = 1_000_000m },
                new CashBox { Id = CashBox.UsdId, Name = "USD", Currency = Currency.Usd });
            setup.Db.ExchangeRates.Add(new ExchangeRate { SdgPerUsd = 500m, EffectiveFromUtc = DateTime.UtcNow.AddDays(-30) });
            await setup.Db.SaveChangesAsync(Ct);
            supplierId = (await setup.Suppliers().CreateAsync(new SaveSupplierRequest("IT Supplier", "0912000000", null, null, CurrencyDto.Sdg, 30, null, true, 0), Ct)).Id;
            productId = (await setup.Catalog().CreateProductAsync(new SaveProductRequest(null, "IT Product", null, null, null, 100m, 0, null, true, 0), Ct)).Id;

            // The same invoice sent twice at once (a retry): one invoice, one stock entry, one ledger line.
            var request = new SavePurchaseInvoiceRequest(supplierId, "P-1", Today, null, CurrencyDto.Sdg, DiscountTypeDto.None, 0, null,
                [new PurchaseLineInput(productId, "B1", Today.AddYears(2), 100, 0, 10m, null)], [], Guid.NewGuid(), 0);
            var twice = await Task.WhenAll(Enumerable.Range(0, 2).Select(async _ =>
            {
                await using var scope = new Scope(connection);
                return await scope.Purchases().CreateAsync(request, Ct);
            }));
            Assert.Equal(twice[0].Id, twice[1].Id);
            invoiceA = twice[0].Id;
            // Posted from the setup context, which read the supplier before the two requests above: the balance still adds up.
            invoiceB = (await setup.Purchases().CreateAsync(request with { SupplierInvoiceNo = "P-2", RequestId = Guid.NewGuid() }, Ct)).Id;
        }

        // Ten payments of 150 at the same time (1,500 for two invoices of 1,000): the oldest is paid, the next one half.
        await Task.WhenAll(Enumerable.Range(0, 10).Select(async _ =>
        {
            await using var scope = new Scope(connection);
            await scope.Payments().CreateAsync(new CreateSupplierPaymentRequest(supplierId, Today, null,
                [new SupplierPaymentPartInput(PaymentMethodDto.Cash, CurrencyDto.Sdg, 150m, null, null, null, null, null)], [], Guid.NewGuid()), Ct);
        }));

        await using (var check = new Scope(connection))
        {
            var supplier = await check.Db.Suppliers.SingleAsync(s => s.Id == supplierId, Ct);
            Assert.Equal(500m, supplier.BalanceSdg);
            Assert.Equal(supplier.BalanceSdg, await check.Db.SupplierLedgerEntries.Where(e => e.SupplierId == supplierId).SumAsync(e => e.CreditSdg - e.DebitSdg, Ct));
            Assert.Equal(2, await check.Db.SupplierLedgerEntries.CountAsync(e => e.EntryType == Domain.Suppliers.SupplierEntryType.Invoice, Ct));
            var a = await check.Db.PurchaseInvoices.SingleAsync(i => i.Id == invoiceA, Ct);
            var b = await check.Db.PurchaseInvoices.SingleAsync(i => i.Id == invoiceB, Ct);
            Assert.Equal((1000m, 500m), (a.Paid, b.Paid));
            Assert.Equal(1500m, await check.Db.SupplierPaymentAllocations.SumAsync(x => x.Amount, Ct));
            Assert.Equal(1_000_000m - 1500m, (await check.Db.CashBoxes.SingleAsync(b => b.Id == CashBox.MainId, Ct)).Balance);
            Assert.Equal(200, await check.Db.StockBatches.Where(x => x.ProductId == productId).SumAsync(x => x.QuantityOnHand, Ct));

            // A 6 MB scan fits (MEDIUMBLOB).
            var big = new byte[6 * 1024 * 1024];
            "%PDF"u8.CopyTo(big);
            var attachment = await check.Purchases().AddAttachmentAsync(invoiceA, new UploadAttachmentRequest("scan.pdf", "application/pdf", big), Ct);
            Assert.Equal(big.Length, (await check.Purchases().GetAttachmentAsync(attachment.Id, Ct)).Content.Length);

            await check.Db.Database.EnsureDeletedAsync(Ct);
        }
    }
}
