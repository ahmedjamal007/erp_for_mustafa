using MedicalTrading.Application.Customers;
using MedicalTrading.Application.Sales;
using MedicalTrading.Application.Treasury;
using MedicalTrading.Contracts.Customers;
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

namespace MedicalTrading.Tests.Sales;

/// <summary>
/// POS + treasury services over the inventory test database. User 1 is an administrator; user 2 is a cashier (role max discount 5 %).
/// The rate is 500 SDG per USD. Accounts: SDG account, USD account; bank "Bank of Khartoum".
/// </summary>
internal sealed class SalesTestContext : IDisposable
{
    public const decimal Rate = 500m;
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());

    public SalesTestContext()
    {
        Inv = new InventoryTestContext();
        Inv.Permissions.IsAdministrator = true;
        Build(1);
    }

    public InventoryTestContext Inv { get; }
    public AppDbContext Db => Inv.Db;
    public FakeClock Clock => Inv.Clock;
    public FakePermissions Permissions => Inv.Permissions;
    public SalesService Sales { get; private set; } = null!;
    public SalesReturnService Returns { get; private set; } = null!;
    public TreasuryService Treasury { get; private set; } = null!;
    public CustomerService Customers { get; private set; } = null!;

    public long CashCustomerId { get; private set; }
    public long SdgAccountId { get; private set; }
    public long UsdAccountId { get; private set; }
    public long BankId { get; private set; }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Acts as another user from now on (same database).</summary>
    public void Use(long userId)
    {
        Inv.Use(userId);
        Build(userId);
    }

    /// <summary>The cashier (user 2) with only the cashier's permissions.</summary>
    public void UseCashier(params string[] extra)
    {
        Permissions.IsAdministrator = false;
        Permissions.Granted.Clear();
        foreach (var p in (string[])[Contracts.Security.Permissions.Sales.Pos, Contracts.Security.Permissions.Sales.Bonus,
                     Contracts.Security.Permissions.Sales.Discount, Contracts.Security.Permissions.Customers.View, .. extra])
            Permissions.Granted.Add(p);
        Use(2);
    }

    private void Build(long userId)
    {
        var user = new TestUser(userId, $"user{userId}");
        var locks = new DbLocks(Db);
        var customerLedger = new CustomerLedger(Db, locks, user, Clock);
        var treasuryLedger = new TreasuryLedger(Db, locks, user, Clock);
        Customers = new CustomerService(Db, locks, Permissions, Clock, _cache, new FakeLiveEvents());
        Treasury = new TreasuryService(Db, locks, treasuryLedger, Clock);
        Sales = new SalesService(Db, locks, user, Permissions, Customers, customerLedger, treasuryLedger, Inv.Notifications, Clock);
        Returns = new SalesReturnService(Db, locks, user, customerLedger, treasuryLedger, new MedicalTrading.Application.Common.RateBook(Db, Clock), Clock);
    }

    public async Task SeedAsync()
    {
        var cashier = new Role { Name = "Cashier", NormalizedName = "CASHIER", MaxDiscountPercent = 5 };
        Db.Users.AddRange(
            new User { Id = 1, UserName = "admin", NormalizedUserName = "ADMIN", FullName = "Admin" },
            new User { Id = 2, UserName = "cashier", NormalizedUserName = "CASHIER", FullName = "Cashier One" },
            new User { Id = 3, UserName = "cashier2", NormalizedUserName = "CASHIER2", FullName = "Cashier Two" });
        Db.Roles.Add(cashier);
        await Db.SaveChangesAsync(Ct);
        Db.UserRoles.AddRange(new UserRole { UserId = 2, RoleId = cashier.Id }, new UserRole { UserId = 3, RoleId = cashier.Id });
        Db.CashBoxes.AddRange(new CashBox { Id = CashBox.MainId, Name = "الخزينة الرئيسية" },
            new CashBox { Id = CashBox.UsdId, Name = "خزينة الدولار", Currency = Domain.Treasury.Currency.Usd });
        var cash = new Customer { Code = "C000000", Name = "عميل نقدي", IsCashCustomer = true };
        Db.Customers.Add(cash);
        Db.ExchangeRates.Add(new ExchangeRate { SdgPerUsd = Rate, EffectiveFromUtc = Clock.UtcNow.AddDays(-1) });
        await Db.SaveChangesAsync(Ct);
        CashCustomerId = cash.Id;

        SdgAccountId = (await Treasury.SaveBankAccountAsync(null,
            new SaveBankAccountRequest("Bank of Khartoum", "Company", "SDG-001", null, CurrencyDto.Sdg, 1000, true, null, 0), Ct)).Id;
        UsdAccountId = (await Treasury.SaveBankAccountAsync(null,
            new SaveBankAccountRequest("Bank of Khartoum", "Company", "USD-001", null, CurrencyDto.Usd, 0, true, null, 0), Ct)).Id;
        BankId = (await Treasury.SaveBankAsync(null, new SaveBankRequest("بنك الخرطوم", "Bank of Khartoum", true, 0), Ct)).Id;
    }

    public async Task<long> CustomerAsync(string name = "صيدلية الشفاء") =>
        (await Customers.CreateAsync(new SaveCustomerRequest(name, null, null, null, null, true, 0), Ct)).Id;

    /// <summary>A product with stock: (productId, batchId).</summary>
    public async Task<(long ProductId, long BatchId)> StockedProductAsync(string name = "Syringe 5ml", decimal price = 100m, int quantity = 10,
        decimal cost = 60m, DateOnly? expiry = null, string? batch = null)
    {
        var product = await Inv.ProductAsync(name, price);
        await Inv.ReceiveAsync(product.Id, quantity, cost, expiry ?? new DateOnly(2028, 1, 1), batch);
        return (product.Id, await BatchAsync(product.Id, batch));
    }

    public async Task<long> ReceiveAsync(long productId, int quantity, decimal cost, DateOnly expiry, string batch)
    {
        await Inv.ReceiveAsync(productId, quantity, cost, expiry, batch);
        return await BatchAsync(productId, batch);
    }

    private Task<long> BatchAsync(long productId, string? batch) =>
        Db.StockBatches.Where(b => b.ProductId == productId && (batch == null || b.BatchNo == batch)).OrderByDescending(b => b.Id)
            .Select(b => b.Id).FirstAsync(Ct);

    public async Task<DraftDto> DraftAsync(long? customerId, IReadOnlyList<DraftLineInput> lines, IReadOnlyList<DraftPaymentInput>? payments = null,
        DiscountTypeDto discountType = DiscountTypeDto.None, decimal discount = 0)
    {
        var draft = await Sales.CreateDraftAsync(Ct);
        return await Sales.SaveDraftAsync(draft.Id, new SaveDraftRequest(customerId, discountType, discount, null, lines, payments ?? [], draft.Version), Ct);
    }

    public Task<SalesInvoiceDto> ConfirmAsync(DraftDto draft) => Sales.ConfirmAsync(draft.Id, new ConfirmDraftRequest(draft.Version), Ct);

    public static DraftLineInput Line(long productId, int quantity, int bonus = 0, long? batchId = null, decimal? price = null) =>
        new(productId, batchId, quantity, bonus, price ?? 0, price is not null);

    public static DraftPaymentInput Cash(decimal amount, CurrencyDto currency = CurrencyDto.Sdg) =>
        new(PaymentMethodDto.Cash, currency, amount, null, null, null, null, null, null);

    public static DraftPaymentInput Transfer(decimal amount, long accountId, CurrencyDto currency = CurrencyDto.Sdg, string reference = "TRX-1") =>
        new(PaymentMethodDto.BankTransfer, currency, amount, accountId, null, null, reference, null, null);

    public DraftPaymentInput Cheque(decimal amount, string chequeNo, DateOnly? date = null) =>
        new(PaymentMethodDto.Cheque, CurrencyDto.Sdg, amount, SdgAccountId, BankId, chequeNo, "CHQ-TRX", date ?? new DateOnly(2027, 1, 15), null);

    public void Dispose()
    {
        Inv.Dispose();
        _cache.Dispose();
    }
}
