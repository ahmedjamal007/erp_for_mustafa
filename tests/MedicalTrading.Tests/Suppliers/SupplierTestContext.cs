using MedicalTrading.Application.Common;
using MedicalTrading.Application.Customers;
using MedicalTrading.Application.Suppliers;
using MedicalTrading.Application.Treasury;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Contracts.Suppliers;
using MedicalTrading.Contracts.Treasury;
using MedicalTrading.Domain.Settings;
using MedicalTrading.Domain.Treasury;
using MedicalTrading.Infrastructure.Persistence;
using MedicalTrading.Tests.Sales;
using MedicalTrading.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Tests.Suppliers;

/// <summary>
/// Suppliers, purchases and payments over the POS test database (plan 11). Today is 2026-12-15; the rate is 500 SDG per USD since
/// 2026-12-14 and was 450 from 2026-12-01. The cash box starts with 100,000 SDG; the SDG account with 1,000.
/// </summary>
internal sealed class SupplierTestContext : IDisposable
{
    public static readonly DateOnly Today = new(2026, 12, 15);
    public const decimal OldRate = 450m;

    private readonly Microsoft.Extensions.Caching.Memory.MemoryCache _cache = new(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());

    public SupplierTestContext()
    {
        Pos = new SalesTestContext();
        Build(1);
    }

    public SalesTestContext Pos { get; }
    public AppDbContext Db => Pos.Db;
    public FakeClock Clock => Pos.Clock;
    public SupplierService Suppliers { get; private set; } = null!;
    public PurchaseService Purchases { get; private set; } = null!;
    public SupplierPaymentService Payments { get; private set; } = null!;
    public CustomerPaymentService CustomerPayments { get; private set; } = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private void Build(long userId)
    {
        var user = new TestUser(userId, $"user{userId}");
        var locks = new DbLocks(Db);
        var rates = new RateBook(Db, Clock);
        var ledger = new SupplierLedger(Db, locks, user, Clock);
        var treasury = new TreasuryLedger(Db, locks, user, Clock);
        var accounts = new SupplierAccounts(Db, locks, ledger, treasury, user, rates);
        Purchases = new PurchaseService(Db, locks, user, Pos.Permissions, ledger, accounts, rates, Clock);
        Suppliers = new SupplierService(Db, locks, rates, Purchases, _cache);
        Payments = new SupplierPaymentService(Db, locks, Pos.Permissions, accounts, rates);
        CustomerPayments = new CustomerPaymentService(Db, locks, Pos.Permissions, new CustomerLedger(Db, locks, user, Clock), treasury, user, rates);
    }

    /// <summary>Only these permissions from now on (not an administrator).</summary>
    public void Only(params string[] permissions)
    {
        Pos.Permissions.IsAdministrator = false;
        Pos.Permissions.Granted.Clear();
        foreach (var p in permissions) Pos.Permissions.Granted.Add(p);
    }

    public async Task SeedAsync()
    {
        await Pos.SeedAsync();
        Db.ExchangeRates.Add(new ExchangeRate { SdgPerUsd = OldRate, EffectiveFromUtc = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc) });
        (await Db.CashBoxes.FirstAsync(b => b.Id == CashBox.MainId, Ct)).Balance = 100_000m;
        await Db.SaveChangesAsync(Ct);
    }

    public async Task<long> SupplierAsync(string name = "شركة النيل للأدوية", string? phone = null, int terms = 30, CurrencyDto currency = CurrencyDto.Sdg) =>
        (await Suppliers.CreateAsync(new SaveSupplierRequest(name, phone, null, null, currency, terms, null, true, 0), Ct)).Id;

    public async Task<long> ProductAsync(string name = "Syringe 5ml", decimal price = 100m) => (await Pos.Inv.ProductAsync(name, price)).Id;

    public static PurchaseLineInput Line(long productId, int quantity, decimal price, int bonus = 0, string batch = "B1", DateOnly? expiry = null,
        decimal? newRetail = null) =>
        new(productId, batch, expiry ?? new DateOnly(2028, 6, 30), quantity, bonus, price, newRetail);

    public Task<PurchaseInvoiceDto> InvoiceAsync(long supplierId, IReadOnlyList<PurchaseLineInput> lines, string number = "S-100",
        CurrencyDto currency = CurrencyDto.Sdg, DateOnly? date = null, DateOnly? due = null, IReadOnlyList<SupplierPaymentPartInput>? payments = null,
        DiscountTypeDto discountType = DiscountTypeDto.None, decimal discount = 0, Guid? requestId = null) =>
        Purchases.CreateAsync(new SavePurchaseInvoiceRequest(supplierId, number, date ?? Today, due, currency, discountType, discount, null, lines,
            payments ?? [], requestId ?? Guid.NewGuid(), 0), Ct);

    public static SavePurchaseInvoiceRequest Edit(PurchaseInvoiceDto invoice, IReadOnlyList<PurchaseLineInput> lines) =>
        new(invoice.SupplierId, invoice.SupplierInvoiceNo, invoice.InvoiceDate, invoice.DueDate, invoice.Currency, invoice.DiscountType,
            invoice.DiscountValue, invoice.Notes, lines, [], Guid.NewGuid(), invoice.Version);

    public Task<SupplierPaymentDto> PayAsync(long supplierId, IReadOnlyList<SupplierPaymentPartInput> parts, IReadOnlyList<AllocationInput>? allocations = null,
        DateOnly? date = null) =>
        Payments.CreateAsync(new CreateSupplierPaymentRequest(supplierId, date ?? Today, null, parts, allocations ?? [], Guid.NewGuid()), Ct);

    public static SupplierPaymentPartInput Cash(decimal amount) => new(PaymentMethodDto.Cash, CurrencyDto.Sdg, amount, null, null, null, null, null);

    public static SupplierPaymentPartInput Transfer(decimal amount, long accountId, CurrencyDto currency = CurrencyDto.Sdg) =>
        new(PaymentMethodDto.BankTransfer, currency, amount, accountId, null, null, "TRX-9", null);

    public static SupplierPaymentPartInput OurCheque(decimal amount, long accountId, string number, DateOnly? date = null, CurrencyDto currency = CurrencyDto.Sdg) =>
        new(PaymentMethodDto.Cheque, currency, amount, accountId, number, date ?? Today, null, null);

    public async Task<decimal> BalanceAsync(long supplierId) => (await Db.Suppliers.AsNoTracking().FirstAsync(s => s.Id == supplierId, Ct)).BalanceSdg;

    public async Task<decimal> LedgerSumAsync(long supplierId) =>
        await Db.SupplierLedgerEntries.Where(e => e.SupplierId == supplierId).SumAsync(e => e.CreditSdg - e.DebitSdg, Ct);

    public async Task<int> StockAsync(long productId) => await Db.StockBatches.Where(b => b.ProductId == productId).SumAsync(b => b.QuantityOnHand, Ct);

    public async Task<decimal> CashBoxAsync(long id = CashBox.MainId) => (await Db.CashBoxes.AsNoTracking().FirstAsync(b => b.Id == id, Ct)).Balance;

    public async Task<decimal> AccountAsync(long id) => (await Db.BankAccounts.AsNoTracking().FirstAsync(a => a.Id == id, Ct)).Balance;

    public void Dispose()
    {
        Pos.Dispose();
        _cache.Dispose();
    }
}
