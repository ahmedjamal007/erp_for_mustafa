using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Application.Customers;
using MedicalTrading.Application.Inventory;
using MedicalTrading.Application.Notifications;
using MedicalTrading.Application.Sales;
using MedicalTrading.Application.Treasury;
using MedicalTrading.Contracts.Customers;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Contracts.Treasury;
using MedicalTrading.Domain.Customers;
using MedicalTrading.Domain.Identity;
using MedicalTrading.Domain.Settings;
using MedicalTrading.Domain.Treasury;
using MedicalTrading.Infrastructure.Persistence;
using MedicalTrading.Tests.Inventory;
using MedicalTrading.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using MySql.Data.MySqlClient;
using static MedicalTrading.Tests.Sales.SalesTestContext;

namespace MedicalTrading.Tests.Sales;

/// <summary>
/// POS confirmation races on real MySQL (row locks, unique indexes). Opt-in: MT_BACKUP_IT_CONNECTION. Uses the scratch database
/// &lt;db&gt;_verify (created and dropped here), never the real one.
/// </summary>
[Collection(MySqlVerifyDatabase.Name)]
public sealed class SalesMySqlIntegrationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Records the "stock changed" signals, as the API's hub would send them.</summary>
    private sealed class StockSignal : INotificationSignal
    {
        public List<IReadOnlyCollection<long>> Sent { get; } = [];
        public void Changed() { }
        public void StockChanged(IReadOnlyCollection<long> productIds) => Sent.Add(productIds);
    }

    private sealed class Scope(string connection, long userId, INotificationSignal? signal = null) : IAsyncDisposable
    {
        private static readonly FakeClock Clock = new(DateTime.UtcNow) { Zone = TimeZoneInfo.Local };
        private readonly MemoryCache _cache = new(new MemoryCacheOptions());
        private readonly TestUser _user = new(userId, $"u{userId}");

        public AppDbContext Db { get; } = new(new DbContextOptionsBuilder<AppDbContext>()
            .UseMySQL(connection, m => m.MigrationsHistoryTable("__ef_migrations_history"))
            .AddInterceptors(new NotificationSignalInterceptor()).Options, new TestUser(userId, $"u{userId}"), Clock, signal);

        public FakePermissions Permissions { get; } = new() { IsAdministrator = true };

        public CustomerService Customers() => new(Db, new DbLocks(Db), Permissions, Clock, _cache, new FakeLiveEvents());

        public TreasuryService Treasury() => new(Db, new DbLocks(Db), new TreasuryLedger(Db, new DbLocks(Db), _user, Clock), Clock);

        public SalesService Sales()
        {
            var locks = new DbLocks(Db);
            return new SalesService(Db, locks, _user, Permissions, Customers(), new CustomerLedger(Db, locks, _user, Clock),
                new TreasuryLedger(Db, locks, _user, Clock), new NotificationService(Db, _user, new FakeAccess(), Clock), Clock);
        }

        public CatalogService Catalog()
        {
            var locks = new DbLocks(Db);
            return new CatalogService(Db, locks, new NumberSequences(Db, locks), Permissions, new InventoryClock(Db, Clock));
        }

        public StockService Stock()
        {
            var locks = new DbLocks(Db);
            return new StockService(Db, locks, new StockLedger(Db, _user, Clock), new NumberSequences(Db, locks), Permissions, _user,
                new InventoryClock(Db, Clock), new NotificationService(Db, _user, new FakeAccess(), Clock));
        }

        public async Task<DraftDto> DraftAsync(long customerId, IReadOnlyList<DraftLineInput> lines, IReadOnlyList<DraftPaymentInput> payments)
        {
            var sales = Sales();
            var draft = await sales.CreateDraftAsync(Ct);
            return await sales.SaveDraftAsync(draft.Id, new SaveDraftRequest(customerId, DiscountTypeDto.None, 0, null, lines, payments, draft.Version), Ct);
        }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            _cache.Dispose();
        }
    }

    [Fact]
    public async Task Concurrent_confirmations_never_oversell_double_book_or_reuse_a_cheque()
    {
        var baseConnection = Environment.GetEnvironmentVariable("MT_BACKUP_IT_CONNECTION");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(baseConnection), "Set MT_BACKUP_IT_CONNECTION to run against MySQL.");
        var builder = new MySqlConnectionStringBuilder(baseConnection);
        builder.Database += "_verify";
        var connection = builder.ConnectionString;

        long cashier1, cashier2, customer, bankId, accountId;
        await using (var setup = new Scope(connection, 0))
        {
            await setup.Db.Database.EnsureDeletedAsync(Ct);
            await setup.Db.Database.MigrateAsync(Ct);

            // Plan 10 §8: the ready-made roles get the POS / treasury permissions and their discount limits.
            var roles = await setup.Db.Roles.Include(r => r.Permissions).ToDictionaryAsync(r => r.NormalizedName, Ct);
            Assert.Equal((5m, 100m), (roles["CASHIER"].MaxDiscountPercent, roles["MANAGER"].MaxDiscountPercent));
            Assert.Equal(["sales.bonus", "sales.discount", "sales.pos"],
                roles["CASHIER"].Permissions.Select(p => p.Permission).Where(p => p.StartsWith("sales.", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
            Assert.Contains(roles["ACCOUNTANT"].Permissions, p => p.Permission == "treasury.view");
            Assert.DoesNotContain(roles["STOREKEEPER"].Permissions, p => p.Permission.StartsWith("sales.", StringComparison.Ordinal));

            var u1 = new User { UserName = "c1", NormalizedUserName = "C1", FullName = "Cashier 1" };
            var u2 = new User { UserName = "c2", NormalizedUserName = "C2", FullName = "Cashier 2" };
            setup.Db.Users.AddRange(u1, u2);
            setup.Db.CashBoxes.AddRange(new CashBox { Id = CashBox.MainId, Name = "Main" }, new CashBox { Id = CashBox.UsdId, Name = "USD", Currency = Currency.Usd });
            setup.Db.Customers.Add(new Customer { Code = "C000000", Name = "Cash", IsCashCustomer = true });
            setup.Db.ExchangeRates.Add(new ExchangeRate { SdgPerUsd = 500m, EffectiveFromUtc = DateTime.UtcNow.AddDays(-1) });
            await setup.Db.SaveChangesAsync(Ct);
            (cashier1, cashier2) = (u1.Id, u2.Id);
        }
        try
        {
            long product1, product2;
            await using (var s = new Scope(connection, cashier1))
            {
                customer = (await s.Customers().CreateAsync(new SaveCustomerRequest("Pharmacy", null, null, null, null, true, 0), Ct)).Id;
                bankId = (await s.Treasury().SaveBankAsync(null, new SaveBankRequest("Bank", null, true, 0), Ct)).Id;
                accountId = (await s.Treasury().SaveBankAccountAsync(null,
                    new SaveBankAccountRequest("Bank", "Company", "001", null, CurrencyDto.Sdg, 0, true, null, 0), Ct)).Id;
                var expiry = DateOnly.FromDateTime(DateTime.Today).AddYears(1);
                product1 = (await s.Catalog().CreateProductAsync(new SaveProductRequest(null, "Gloves", null, null, null, 100m, 0, null, true, 0), Ct)).Id;
                product2 = (await s.Catalog().CreateProductAsync(new SaveProductRequest(null, "Masks", null, null, null, 100m, 0, null, true, 0), Ct)).Id;
                await s.Stock().CreateReceiptAsync(new CreateStockReceiptRequest(DateOnly.FromDateTime(DateTime.Today), null,
                    [new(product1, "A", expiry, 5, 60m, 100m), new(product2, "B", expiry, 50, 60m, 100m)], Guid.NewGuid()), Ct);
            }

            // 1. Two cashiers sell 4 of the last 5 pieces at the same moment: exactly one invoice, stock 1, never negative.
            var drafts = new List<(long User, DraftDto Draft)>();
            foreach (var user in (long[])[cashier1, cashier2])
            {
                await using var s = new Scope(connection, user);
                drafts.Add((user, await s.DraftAsync(customer, [Line(product1, 4)], [Cash(400)])));
            }
            var outcomes = await Task.WhenAll(drafts.Select(async d =>
            {
                await using var s = new Scope(connection, d.User);
                try { await s.Sales().ConfirmAsync(d.Draft.Id, new ConfirmDraftRequest(d.Draft.Version), Ct); return true; }
                catch (BusinessRuleException) { return false; }
            }));
            Assert.Equal(1, outcomes.Count(ok => ok));

            // 2. The same draft confirmed three times at once (double click, retry): one invoice, the same answer each time.
            DraftDto again;
            await using (var s = new Scope(connection, cashier1)) again = await s.DraftAsync(customer, [Line(product2, 1)], [Cash(100)]);
            var ids = await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
            {
                await using var s = new Scope(connection, cashier1);
                return (await s.Sales().ConfirmAsync(again.Id, new ConfirmDraftRequest(again.Version), Ct)).Id;
            }));
            Assert.Single(ids.Distinct());

            // 2b. Real-time stock (POS screens): the sale's products are signalled once, after the transaction commits.
            var signal = new StockSignal();
            await using (var s = new Scope(connection, cashier1, signal))
            {
                var live = await s.DraftAsync(customer, [Line(product2, 1)], [Cash(100)]);
                Assert.Empty(signal.Sent); // saving a draft moves no stock
                await s.Sales().ConfirmAsync(live.Id, new ConfirmDraftRequest(live.Version), Ct);
            }
            Assert.Equal([product2], Assert.Single(signal.Sent));

            // 3. Two invoices with the same cheque (bank + number) at the same moment: one cheque is recorded.
            var chequeDrafts = new List<DraftDto>();
            for (var i = 0; i < 2; i++)
            {
                await using var s = new Scope(connection, cashier1);
                chequeDrafts.Add(await s.DraftAsync(customer, [Line(product2, 2)],
                    [new DraftPaymentInput(PaymentMethodDto.Cheque, CurrencyDto.Sdg, 200m, accountId, bankId, "555", "T", DateOnly.FromDateTime(DateTime.Today), null)]));
            }
            var chequeOutcomes = await Task.WhenAll(chequeDrafts.Select(async d =>
            {
                await using var s = new Scope(connection, cashier1);
                try { await s.Sales().ConfirmAsync(d.Id, new ConfirmDraftRequest(d.Version), Ct); return true; }
                catch (BusinessRuleException) { return false; }
                catch (DbUpdateException) { return false; } // the unique index (bank, cheque no.) — the API answers 409
            }));
            Assert.Equal(1, chequeOutcomes.Count(ok => ok));

            // 4. Many cashiers at once: numbers unique and gap-free; balances = Σ movements.
            var parallel = new List<DraftDto>();
            for (var i = 0; i < 8; i++)
            {
                await using var s = new Scope(connection, i % 2 == 0 ? cashier1 : cashier2);
                parallel.Add(await s.DraftAsync(customer, [Line(product2, 1)], [Cash(60), Transfer(40, accountId, reference: $"T{i}")]));
            }
            await Task.WhenAll(parallel.Select(async (d, i) =>
            {
                await using var s = new Scope(connection, i % 2 == 0 ? cashier1 : cashier2);
                await s.Sales().ConfirmAsync(d.Id, new ConfirmDraftRequest(d.Version), Ct);
            }));

            await using var check = new Scope(connection, cashier1);
            Assert.Equal(1, await check.Db.StockBatches.Where(b => b.ProductId == product1).SumAsync(b => b.QuantityOnHand, Ct));
            Assert.Equal(50 - 1 - 1 - 2 - 8, await check.Db.StockBatches.Where(b => b.ProductId == product2).SumAsync(b => b.QuantityOnHand, Ct));
            var numbers = await check.Db.SalesInvoices.OrderBy(i => i.InvoiceNo).Select(i => i.InvoiceNo).ToListAsync(Ct);
            var year = DateTime.Now.Year;
            Assert.Equal(Enumerable.Range(1, 12).Select(n => $"INV-{year}-{n:D6}"), numbers);
            Assert.Equal(1, await check.Db.IncomingCheques.CountAsync(Ct));
            // The POS product search (sellable vs expired stock) runs as SQL on MySQL.
            Assert.Equal((1, 0), (await check.Sales().SearchProductsAsync("Gloves", Ct)).Select(p => (p.AvailableQty, p.ExpiredQty)).Single());

            var c = await check.Db.Customers.SingleAsync(x => x.Id == customer, Ct);
            Assert.Equal(c.BalanceSdg, await check.Db.CustomerLedgerEntries.Where(e => e.CustomerId == customer).SumAsync(e => e.DebitSdg - e.CreditSdg, Ct));
            Assert.Equal(200m, c.BalanceSdg); // only the pending cheque is still owed
            var box = await check.Db.CashBoxes.SingleAsync(b => b.Id == CashBox.MainId, Ct);
            Assert.Equal(400m + 100m + 100m + 8 * 60m, box.Balance);
            Assert.Equal(box.Balance, await check.Db.TreasuryMovements
                .Where(m => m.AccountKind == TreasuryAccountKind.CashBox && m.AccountId == CashBox.MainId).SumAsync(m => m.Amount, Ct));
            var account = await check.Db.BankAccounts.SingleAsync(Ct);
            Assert.Equal((320m, account.Balance), (8 * 40m, await check.Db.TreasuryMovements
                .Where(m => m.AccountKind == TreasuryAccountKind.BankAccount).SumAsync(m => m.Amount, Ct)));
        }
        finally
        {
            await using var cleanup = new Scope(connection, 0);
            await cleanup.Db.Database.EnsureDeletedAsync(Ct);
        }
    }
}
