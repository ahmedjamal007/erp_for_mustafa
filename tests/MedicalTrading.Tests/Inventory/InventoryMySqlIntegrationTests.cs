using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Application.Inventory;
using MedicalTrading.Application.Notifications;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Infrastructure.Persistence;
using MedicalTrading.Tests.Support;
using Microsoft.EntityFrameworkCore;
using MySql.Data.MySqlClient;

namespace MedicalTrading.Tests.Inventory;

/// <summary>
/// Row locks and READ COMMITTED transactions on real MySQL (the in-memory provider ignores both). Opt-in: set
/// MT_BACKUP_IT_CONNECTION. Uses the scratch database &lt;db&gt;_verify (created and dropped here), never the real one;
/// do not run it while a backup is being verified.
/// </summary>
[Collection(MySqlVerifyDatabase.Name)]
public sealed class InventoryMySqlIntegrationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Scope(string connection, long userId) : IAsyncDisposable
    {
        // The PC's own time zone: the test dates receipts with DateTime.Today (local), so "today" must be the same day.
        private static readonly FakeClock Clock = new(DateTime.UtcNow) { Zone = TimeZoneInfo.Local };
        public AppDbContext Db { get; } = new(new DbContextOptionsBuilder<AppDbContext>()
            .UseMySQL(connection, m => m.MigrationsHistoryTable("__ef_migrations_history")).Options, new TestUser(userId, $"u{userId}"), Clock);

        public StockService Stock()
        {
            var user = new TestUser(userId, $"u{userId}");
            var locks = new DbLocks(Db);
            return new StockService(Db, locks, new StockLedger(Db, user, Clock), new NumberSequences(Db, locks), new FakePermissions(), user,
                new InventoryClock(Db, Clock), new NotificationService(Db, user, new FakeAccess(), Clock));
        }

        public CatalogService Catalog()
        {
            var locks = new DbLocks(Db);
            return new CatalogService(Db, locks, new NumberSequences(Db, locks), new FakePermissions(), new InventoryClock(Db, Clock));
        }

        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }

    [Fact]
    public async Task Concurrent_operations_never_break_the_stock_rules()
    {
        var baseConnection = Environment.GetEnvironmentVariable("MT_BACKUP_IT_CONNECTION");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(baseConnection), "Set MT_BACKUP_IT_CONNECTION to run against MySQL.");
        var builder = new MySqlConnectionStringBuilder(baseConnection);
        builder.Database += "_verify";
        var connection = builder.ConnectionString;

        await using (var setup = new Scope(connection, 1))
        {
            await setup.Db.Database.EnsureDeletedAsync(Ct);
            await setup.Db.Database.MigrateAsync(Ct);

            // The ready-made roles of plan 08 §3 are created by the migration, with their permissions.
            var roles = await setup.Db.Roles.Include(r => r.Permissions).ToListAsync(Ct);
            Assert.Equal(["Accountant", "Cashier", "Manager", "Storekeeper"], roles.Select(r => r.Name).Order(StringComparer.Ordinal));
            Assert.Contains(roles.Single(r => r.Name == "Manager").Permissions, p => p.Permission == "inventory.adjustments.approve");
            Assert.DoesNotContain(roles.Single(r => r.Name == "Storekeeper").Permissions, p => p.Permission == "inventory.adjustments.approve");
        }
        try
        {
            long productId;
            long batchId;
            var expiry = DateOnly.FromDateTime(DateTime.Today).AddYears(1);
            await using (var s = new Scope(connection, 1))
            {
                productId = (await s.Catalog().CreateProductAsync(new SaveProductRequest(null, "Gloves", null, null, null, 10m, 0, null, true, 0), Ct)).Id;
                await s.Stock().CreateReceiptAsync(new CreateStockReceiptRequest(DateOnly.FromDateTime(DateTime.Today), null,
                    [new(productId, "A", expiry, 10, 5m, 10m)], Guid.NewGuid()), Ct);
                batchId = await s.Db.StockBatches.Where(b => b.ProductId == productId).Select(b => b.Id).SingleAsync(Ct);
            }

            // 1. Two approvals that together need 16 of the 10 pieces, at the same moment: exactly one succeeds.
            var requests = new List<StockAdjustmentDto>();
            for (var i = 0; i < 2; i++)
            {
                await using var s = new Scope(connection, 1);
                requests.Add(await s.Stock().RequestAdjustmentAsync(new CreateStockAdjustmentRequest(AdjustmentReasonDto.Damaged, null,
                    [new(batchId, -8)], Guid.NewGuid()), Ct));
            }
            var outcomes = await Task.WhenAll(requests.Select(async r =>
            {
                await using var s = new Scope(connection, 2);
                try { await s.Stock().ApproveAdjustmentAsync(r.Id, new DecideAdjustmentRequest(null, r.Version), Ct); return true; }
                catch (BusinessRuleException) { return false; }
            }));
            Assert.Equal(1, outcomes.Count(ok => ok));

            // 2. Ten receipts into the same NEW batch at the same moment: one batch, every piece counted, numbers unique.
            var newExpiry = expiry.AddYears(1);
            var receipts = await Task.WhenAll(Enumerable.Range(0, 10).Select(async _ =>
            {
                await using var s = new Scope(connection, 1);
                return await s.Stock().CreateReceiptAsync(new CreateStockReceiptRequest(DateOnly.FromDateTime(DateTime.Today), null,
                    [new(productId, "B", newExpiry, 3, 7m, 10m)], Guid.NewGuid()), Ct);
            }));
            Assert.Equal(10, receipts.Select(r => r.Number).Distinct().Count());

            await using var check = new Scope(connection, 1);
            var batches = await check.Db.StockBatches.AsNoTracking().Where(b => b.ProductId == productId).OrderBy(b => b.Id).ToListAsync(Ct);
            Assert.Equal([2, 30], batches.Select(b => b.QuantityOnHand));
            Assert.Equal(32, await check.Db.StockMovements.Where(m => m.ProductId == productId).SumAsync(m => m.Quantity, Ct));

            // 2b. Customer ledger: 20 postings to one customer at the same moment; none lost, balance = Σ ledger.
            long customerId;
            await using (var s = new Scope(connection, 1))
            {
                var locksForCustomer = new DbLocks(s.Db);
                customerId = (await new MedicalTrading.Application.Customers.CustomerService(s.Db, locksForCustomer, new FakePermissions(), TimeProvider.System,
                    new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()), new FakeLiveEvents())
                    .CreateAsync(new MedicalTrading.Contracts.Customers.SaveCustomerRequest("Pharmacy", null, null, null, null, true, 0), Ct)).Id;
            }
            await Task.WhenAll(Enumerable.Range(1, 20).Select(async i =>
            {
                await using var s = new Scope(connection, 1);
                var locksForPosting = new DbLocks(s.Db);
                await using var tx = await locksForPosting.BeginAsync(Ct);
                await new MedicalTrading.Application.Customers.CustomerLedger(s.Db, locksForPosting, new TestUser(1, "u1"), TimeProvider.System)
                    .PostAsync(new MedicalTrading.Application.Customers.CustomerPosting(customerId, MedicalTrading.Domain.Customers.CustomerEntryType.Invoice,
                        i, $"INV-{i}", DateTime.UtcNow, 1000m, 0, 0.2m, 5000m, null), Ct);
                await s.Db.SaveChangesAsync(Ct);
                await tx!.CommitAsync(Ct);
            }));
            await using (var s = new Scope(connection, 1))
            {
                Assert.Equal(20_000m, (await s.Db.Customers.SingleAsync(c => c.Id == customerId, Ct)).BalanceSdg);
                Assert.Equal(20_000m, await s.Db.CustomerLedgerEntries.Where(e => e.CustomerId == customerId).SumAsync(e => e.DebitSdg, Ct));
                Assert.Contains(await s.Db.RolePermissions.Where(p => p.Role.NormalizedName == "CASHIER").Select(p => p.Permission).ToListAsync(Ct),
                    p => p == "customers.manage");
                // The overdue calculation and the lookup run on MySQL (invoices of today: nobody is overdue yet).
                var service = new MedicalTrading.Application.Customers.CustomerService(s.Db, new DbLocks(s.Db), new FakePermissions(), TimeProvider.System,
                    new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions()), new FakeLiveEvents());
                Assert.DoesNotContain(await service.GetOverdueAsync(Ct), o => o.Id == customerId);
                Assert.Contains(await service.LookupAsync("Pharmacy", Ct), c => c.Id == customerId && c.Overdue == null);
                Assert.Equal(20, (await service.GetStatementAsync(customerId, null, null, Ct)).Lines.Count);
            }

            // 3. Reset all inventory data on MySQL (foreign keys enforced): everything goes, numbering restarts.
            var user = new TestUser(1, "u1");
            var locks = new DbLocks(check.Db);
            var purge = new InventoryPurgeService(check.Db, locks, new FakePermissions { IsAdministrator = true }, user, new FakeBackupCheck(), TimeProvider.System);
            var reset = await purge.ResetAsync(new ResetInventoryRequest("DELETE"), Ct);
            Assert.Equal(1, reset.Products);
            Assert.False(await check.Db.StockBatches.AnyAsync(Ct));
            Assert.False(await check.Db.StockReceipts.AnyAsync(Ct));
            Assert.Equal("P000001", (await check.Catalog().CreateProductAsync(
                new SaveProductRequest(null, "Again", null, null, null, 1m, 0, null, true, 0), Ct)).Code);
        }
        finally
        {
            await using var cleanup = new Scope(connection, 1);
            await cleanup.Db.Database.EnsureDeletedAsync(Ct);
        }
    }
}
