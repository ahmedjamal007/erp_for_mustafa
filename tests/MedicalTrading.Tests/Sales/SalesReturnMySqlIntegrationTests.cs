using MedicalTrading.Application.Common;
using MedicalTrading.Application.Customers;
using MedicalTrading.Application.Inventory;
using MedicalTrading.Application.Notifications;
using MedicalTrading.Application.Sales;
using MedicalTrading.Application.Treasury;
using MedicalTrading.Contracts.Customers;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Contracts.Sales;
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
/// Plan 14 on real MySQL: every returns query must translate (the in-memory provider evaluates on the client and hides that).
/// Opt-in: MT_BACKUP_IT_CONNECTION. Uses the scratch database &lt;db&gt;_verify (created and dropped here), never the real one.
/// </summary>
[Collection(MySqlVerifyDatabase.Name)]
public sealed class SalesReturnMySqlIntegrationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Scope(string connection, long userId) : IAsyncDisposable
    {
        private static readonly FakeClock Clock = new(DateTime.UtcNow) { Zone = TimeZoneInfo.Local };
        private readonly MemoryCache _cache = new(new MemoryCacheOptions());
        private readonly TestUser _user = new(userId, $"u{userId}");

        public AppDbContext Db { get; } = new(new DbContextOptionsBuilder<AppDbContext>()
            .UseMySQL(connection, m => m.MigrationsHistoryTable("__ef_migrations_history"))
            .AddInterceptors(new NotificationSignalInterceptor()).Options, new TestUser(userId, $"u{userId}"), Clock, null);

        public FakePermissions Permissions { get; } = new() { IsAdministrator = true };

        public CustomerService Customers() => new(Db, new DbLocks(Db), Permissions, Clock, _cache, new FakeLiveEvents());

        public SalesService Sales()
        {
            var locks = new DbLocks(Db);
            return new SalesService(Db, locks, _user, Permissions, Customers(), new CustomerLedger(Db, locks, _user, Clock),
                new TreasuryLedger(Db, locks, _user, Clock), new NotificationService(Db, _user, new FakeAccess(), Clock), Clock);
        }

        public SalesReturnService Returns()
        {
            var locks = new DbLocks(Db);
            return new SalesReturnService(Db, locks, _user, new CustomerLedger(Db, locks, _user, Clock), new TreasuryLedger(Db, locks, _user, Clock),
                new RateBook(Db, Clock), Clock);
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

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            _cache.Dispose();
        }
    }

    [Fact]
    public async Task Find_return_list_print_and_balances_run_on_mysql()
    {
        var baseConnection = Environment.GetEnvironmentVariable("MT_BACKUP_IT_CONNECTION");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(baseConnection), "Set MT_BACKUP_IT_CONNECTION to run against MySQL.");
        var builder = new MySqlConnectionStringBuilder(baseConnection);
        builder.Database += "_verify";
        var connection = builder.ConnectionString;

        long cashier;
        await using (var setup = new Scope(connection, 0))
        {
            await setup.Db.Database.EnsureDeletedAsync(Ct);
            await setup.Db.Database.MigrateAsync(Ct);
            var user = new User { UserName = "c1", NormalizedUserName = "C1", FullName = "Cashier 1" };
            setup.Db.Users.Add(user);
            setup.Db.CashBoxes.AddRange(new CashBox { Id = CashBox.MainId, Name = "Main" }, new CashBox { Id = CashBox.UsdId, Name = "USD", Currency = Currency.Usd });
            setup.Db.Customers.Add(new Customer { Code = "C000000", Name = "Cash", IsCashCustomer = true });
            setup.Db.ExchangeRates.Add(new ExchangeRate { SdgPerUsd = 500m, EffectiveFromUtc = DateTime.UtcNow.AddDays(-1) });
            await setup.Db.SaveChangesAsync(Ct);
            cashier = user.Id;
        }
        try
        {
            await using var s = new Scope(connection, cashier);
            var customer = (await s.Customers().CreateAsync(new SaveCustomerRequest("Pharmacy", null, null, null, null, true, 0), Ct)).Id;
            var product = (await s.Catalog().CreateProductAsync(new SaveProductRequest(null, "Gloves", null, null, null, 100m, 0, null, true, 0), Ct)).Id;
            await s.Stock().CreateReceiptAsync(new CreateStockReceiptRequest(DateOnly.FromDateTime(DateTime.Today), null,
                [new(product, "A", DateOnly.FromDateTime(DateTime.Today).AddYears(1), 10, 60m, 100m)], Guid.NewGuid()), Ct);
            var sales = s.Sales();
            var draft = await sales.CreateDraftAsync(Ct);
            draft = await sales.SaveDraftAsync(draft.Id, new SaveDraftRequest(customer, DiscountTypeDto.None, 0, null, [Line(product, 5)], [Cash(200)], draft.Version), Ct);
            await sales.ConfirmAsync(draft.Id, new ConfirmDraftRequest(draft.Version), Ct); // 500, 300 on credit

            // Found by its digits only, as typed on the screen; no returns yet.
            var invoice = await s.Returns().GetInvoiceForReturnAsync("000001", Ct);
            Assert.Equal((300m, 0, 5), (invoice.OpenSdg, invoice.Returns.Count, invoice.Lines[0].ReturnableQuantity));

            var first = await s.Returns().CreateAsync(new CreateSalesReturnRequest(invoice.InvoiceId,
                [new ReturnLineInput(invoice.Lines[0].InvoiceLineId, 2, 0)], "Damaged", Guid.NewGuid()), Ct);
            Assert.Equal((200m, 200m, 0m), (first.ValueSdg, first.DebtReducedSdg, first.RefundSdg));
            var second = await s.Returns().CreateAsync(new CreateSalesReturnRequest(invoice.InvoiceId,
                [new ReturnLineInput(invoice.Lines[0].InvoiceLineId, 2, 0)], null, Guid.NewGuid()), Ct);
            Assert.Equal((100m, 100m), (second.DebtReducedSdg, second.RefundSdg));

            // With earlier returns: the query that failed on MySQL (ordering the returns of the invoice).
            var again = await s.Returns().GetInvoiceForReturnAsync(invoice.InvoiceNo, Ct);
            Assert.Equal((0m, 400m, 1), (again.OpenSdg, again.ReturnedSdg, again.Lines[0].ReturnableQuantity));
            Assert.Equal([first.ReturnNo, second.ReturnNo], again.Returns.Select(r => r.ReturnNo));

            var list = await s.Returns().SearchAsync(new SalesReturnQuery { From = DateOnly.FromDateTime(DateTime.Today).AddDays(-1), Search = "Pharm" }, Ct);
            Assert.Equal(2, list.TotalCount);
            Assert.Equal("Damaged", (await s.Returns().GetAsync(first.Id, Ct)).Reason);
            Assert.False((await s.Returns().PrintAsync(first.Id, preview: false, Ct)).IsCopy);
            Assert.True((await s.Returns().PrintAsync(first.Id, preview: true, Ct)).IsCopy);

            var today = await sales.GetTodaySummaryAsync(Ct);
            Assert.Equal((2, 400m), (today.ReturnCount, today.ReturnSdg));
            var card = await s.Customers().GetAsync(customer, Ct);
            Assert.Equal((0m, 0m), (card.BalanceSdg, card.BalanceUsd));
            var statement = await s.Customers().GetStatementAsync(customer, null, null, Ct);
            Assert.Contains(statement.Lines, l => l.EntryType == CustomerEntryTypeDto.Refund);
        }
        finally
        {
            await using var cleanup = new Scope(connection, 0);
            await cleanup.Db.Database.EnsureDeletedAsync(Ct);
        }
    }
}
