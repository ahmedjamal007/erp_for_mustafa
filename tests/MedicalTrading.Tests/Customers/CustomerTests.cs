using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Application.Customers;
using MedicalTrading.Contracts.Customers;
using MedicalTrading.Domain.Customers;
using MedicalTrading.Domain.Settings;
using MedicalTrading.Infrastructure.Persistence;
using MedicalTrading.Tests.Inventory;
using MedicalTrading.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace MedicalTrading.Tests.Customers;

public sealed class CustomerTests : IDisposable
{
    private readonly FakeClock _clock = new(new DateTime(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc));
    private readonly AppDbContext _db;
    private readonly FakePermissions _permissions = new();
    private readonly MemoryCache _cache = new(new MemoryCacheOptions());
    private readonly FakeLiveEvents _live = new();
    private readonly CustomerService _customers;
    private readonly CustomerLedger _ledger;

    public CustomerTests()
    {
        _db = TestDb.Create(new TestUser(1, "admin"), _clock);
        var locks = new DbLocks(_db);
        _customers = new CustomerService(_db, locks, _permissions, _clock, _cache, _live);
        _ledger = new CustomerLedger(_db, locks, new TestUser(1, "admin"), _clock);
    }

    public void Dispose()
    {
        _db.Dispose();
        _cache.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<CustomerDto> AddAsync(string name, string? mobile = null) =>
        _customers.CreateAsync(new SaveCustomerRequest(name, mobile, null, null, null, true, 0), Ct);

    private async Task PostAsync(long customerId, CustomerEntryType type, long sourceId, decimal debit, decimal credit, DateTime? at = null)
    {
        await _ledger.PostAsync(new CustomerPosting(customerId, type, sourceId, $"DOC-{sourceId}", at ?? _clock.UtcNow, debit, credit,
            decimal.Round((debit + credit) / 5000m, 2), 5000m, null), Ct);
        await _db.SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task Customers_are_numbered_and_found_by_name_mobile_or_code()
    {
        var first = await AddAsync("صيدلية الشفاء", "0912 345 678");
        var second = await AddAsync("Al Amal Pharmacy");

        Assert.Equal(("C000001", "C000002"), (first.Code, second.Code));
        Assert.Single((await _customers.SearchAsync(new CustomerQuery { Search = "الشفاء" }, Ct)).Items);
        Assert.Single((await _customers.SearchAsync(new CustomerQuery { Search = "0912345678" }, Ct)).Items); // typed without spaces
        Assert.Equal(second.Id, Assert.Single((await _customers.SearchAsync(new CustomerQuery { Search = "C000002" }, Ct)).Items).Id);
    }

    [Fact]
    public async Task Mobile_is_optional_but_one_number_belongs_to_one_customer()
    {
        await AddAsync("No phone");
        await AddAsync("Also no phone");
        var a = await AddAsync("Branch A", "0912 000 000");

        // The same number written differently is still the same number.
        foreach (var same in new[] { "0912000000", "0912-000-000", "+249 912 000 000", "00249912000000", "٠٩١٢٠٠٠٠٠٠" })
            Assert.Contains("C000003", (await Assert.ThrowsAsync<ConflictException>(() => AddAsync("Branch B", same))).Message);

        var b = await AddAsync("Branch B", "0912000001");
        await Assert.ThrowsAsync<ConflictException>(() =>
            _customers.UpdateAsync(b.Id, new SaveCustomerRequest("Branch B", "0912000000", null, null, null, true, b.Version), Ct));
        // Saving a customer with its own number is fine.
        await _customers.UpdateAsync(a.Id, new SaveCustomerRequest("Branch A renamed", "0912000000", null, null, null, true, a.Version), Ct);

        var ex = await Assert.ThrowsAsync<ValidationException>(() => AddAsync("Bad", "call me"));
        Assert.Contains("Mobile", ex.Errors.Keys);
        await Assert.ThrowsAsync<ValidationException>(() => AddAsync("   "));
    }

    [Fact]
    public async Task The_same_name_is_reported_so_the_desktop_can_warn()
    {
        var existing = await AddAsync("Ahmed Ali");
        Assert.Equal(existing.Id, Assert.Single(await _customers.FindSameNameAsync(" Ahmed Ali ", null, Ct)).Id);
        Assert.Empty(await _customers.FindSameNameAsync("Ahmed Ali", existing.Id, Ct)); // itself, when editing
    }

    [Fact]
    public async Task A_document_posts_once_and_the_balance_is_the_sum_of_the_ledger()
    {
        var c = await AddAsync("Customer");
        await PostAsync(c.Id, CustomerEntryType.Invoice, 1, 500_000m, 0);
        await PostAsync(c.Id, CustomerEntryType.Invoice, 1, 500_000m, 0); // the same invoice again: ignored
        await PostAsync(c.Id, CustomerEntryType.DebtPayment, 1, 0, 200_000m);

        Assert.Equal(300_000m, (await _customers.GetAsync(c.Id, Ct)).BalanceSdg);
        Assert.Equal(2, await _db.CustomerLedgerEntries.CountAsync(Ct));
        _permissions.IsAdministrator = true;
        Assert.Empty((await _customers.CheckBalancesAsync(Ct)).Mismatches);
    }

    /// <summary>A ledger row at its own rate (USD = SDG ÷ rate), as the POS and debt payments post them.</summary>
    private async Task PostAtRateAsync(long customerId, CustomerEntryType type, long sourceId, decimal debit, decimal credit, decimal rate,
        int daysAgo)
    {
        await _ledger.PostAsync(new CustomerPosting(customerId, type, sourceId, $"DOC-{sourceId}", _clock.UtcNow.AddDays(-daysAgo), debit, credit,
            decimal.Round((debit + credit) / rate, 2), rate, null), Ct);
        await _db.SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task The_usd_balance_keeps_each_invoices_own_rate_and_payments_settle_the_oldest_first()
    {
        // The client's example (plan 12, Q4): 300,000 at 3,000 = 100 USD and 350,000 at 3,500 = 100 USD → 650,000 SDG / 200 USD.
        var c = await AddAsync("Customer");
        await PostAtRateAsync(c.Id, CustomerEntryType.Invoice, 1, 300_000m, 0, 3_000m, daysAgo: 40);
        await PostAtRateAsync(c.Id, CustomerEntryType.Invoice, 2, 350_000m, 0, 3_500m, daysAgo: 10);
        _db.ExchangeRates.Add(new ExchangeRate { SdgPerUsd = 6_000m, EffectiveFromUtc = _clock.UtcNow.AddHours(-1) }); // today's rate is not used
        await _db.SaveChangesAsync(Ct);

        var before = await _customers.GetAsync(c.Id, Ct);
        Assert.Equal((650_000m, 200m), (before.BalanceSdg, before.BalanceUsd));
        Assert.Equal(200m, Assert.Single((await _customers.SearchAsync(new CustomerQuery(), Ct)).Items).BalanceUsd);

        // Overdue (N = 30): only the first invoice, in USD at its own rate; the whole balance in USD next to it.
        var overdue = Assert.Single(await _customers.GetOverdueAsync(Ct));
        Assert.Equal((300_000m, 100m, 200m), (overdue.Overdue.AmountSdg, overdue.Overdue.AmountUsd, overdue.BalanceUsd));

        // 300,000 settles the oldest invoice completely; then half of the second leaves 50 USD.
        await PostAtRateAsync(c.Id, CustomerEntryType.DebtPayment, 3, 0, 300_000m, 6_000m, daysAgo: 2);
        Assert.Equal((350_000m, 100m), ((await _customers.GetAsync(c.Id, Ct)).BalanceSdg, (await _customers.GetAsync(c.Id, Ct)).BalanceUsd));
        Assert.Empty(await _customers.GetOverdueAsync(Ct));
        await PostAtRateAsync(c.Id, CustomerEntryType.DebtPayment, 4, 0, 175_000m, 6_000m, daysAgo: 1);
        Assert.Equal(50m, (await _customers.GetAsync(c.Id, Ct)).BalanceUsd);

        // A statement that ends before the payments shows the USD of that day.
        var past = await _customers.GetStatementAsync(c.Id, null, DateOnly.FromDateTime(_clock.UtcNow.AddDays(-5)), Ct);
        Assert.Equal((650_000m, 200m, 50m), (past.ClosingBalanceSdg, past.ClosingBalanceUsd, past.BalanceUsd));

        await PostAtRateAsync(c.Id, CustomerEntryType.DebtPayment, 5, 0, 175_000m, 6_000m, daysAgo: 0);
        Assert.Equal(0m, (await _customers.GetAsync(c.Id, Ct)).BalanceUsd);
    }

    [Fact]
    public async Task Money_paid_on_an_invoice_settles_that_invoice_not_an_older_debt()
    {
        var c = await AddAsync("Customer");
        await PostAtRateAsync(c.Id, CustomerEntryType.Invoice, 1, 300_000m, 0, 3_000m, daysAgo: 40);
        // A new sale paid in full at the counter: the old debt is still unpaid (and still overdue).
        await PostAtRateAsync(c.Id, CustomerEntryType.Invoice, 2, 350_000m, 0, 3_500m, daysAgo: 1);
        await PostAtRateAsync(c.Id, CustomerEntryType.InvoicePayment, 2, 0, 350_000m, 3_500m, daysAgo: 1);

        Assert.Equal(100m, (await _customers.GetAsync(c.Id, Ct)).BalanceUsd);
        var overdue = Assert.Single(await _customers.GetOverdueAsync(Ct));
        Assert.Equal((300_000m, 100m, 40), (overdue.Overdue.AmountSdg, overdue.Overdue.AmountUsd, overdue.Overdue.Days));
    }

    [Fact]
    public void A_cleared_cheque_of_an_invoice_settles_that_invoice_and_other_money_the_oldest()
    {
        var day = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        CustomerDebts.Row R(long id, CustomerEntryType type, long source, decimal debit, decimal credit, decimal usd, long? invoice = null) =>
            new(id, day.AddDays(id), type, source, $"DOC-{source}", debit, credit, usd, invoice);

        var open = CustomerDebts.Settle(
        [
            R(1, CustomerEntryType.Invoice, 10, 300m, 0, 3m),
            R(2, CustomerEntryType.Invoice, 11, 400m, 0, 5m),
            R(3, CustomerEntryType.ChequeCleared, 90, 0, 100m, 1m, invoice: 11), // the cheque given with invoice 11
            R(4, CustomerEntryType.DebtPayment, 91, 0, 150m, 1m),               // settles the oldest
        ]);

        Assert.Equal([(10L, 150m, 1.5m), (11L, 300m, 3.75m)], open.Select(d => (d.SourceId, d.OpenSdg, d.OpenUsd)));
        Assert.Equal(5.25m, CustomerDebts.Usd(open));
    }

    [Fact]
    public async Task Statement_has_opening_running_and_closing_balances()
    {
        var c = await AddAsync("Customer");
        var day1 = new DateTime(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc);
        await PostAsync(c.Id, CustomerEntryType.Invoice, 1, 100m, 0, day1);
        await PostAsync(c.Id, CustomerEntryType.Invoice, 2, 50m, 0, day1.AddDays(2));
        await PostAsync(c.Id, CustomerEntryType.DebtPayment, 3, 0, 30m, day1.AddDays(3));

        var all = await _customers.GetStatementAsync(c.Id, null, null, Ct);
        Assert.Equal((0m, 150m, 30m, 120m), (all.OpeningBalanceSdg, all.TotalDebitSdg, all.TotalCreditSdg, all.ClosingBalanceSdg));
        Assert.Equal([100m, 150m, 120m], all.Lines.Select(l => l.BalanceSdg));

        var part = await _customers.GetStatementAsync(c.Id, new DateOnly(2026, 12, 12), new DateOnly(2026, 12, 12), Ct);
        Assert.Equal((100m, 150m), (part.OpeningBalanceSdg, part.ClosingBalanceSdg));
        Assert.Single(part.Lines);
    }

    [Fact]
    public async Task Only_an_administrator_deletes_and_only_a_customer_without_transactions()
    {
        var unused = await AddAsync("Unused");
        var used = await AddAsync("Used");
        await PostAsync(used.Id, CustomerEntryType.Invoice, 1, 10m, 0);

        await Assert.ThrowsAsync<ForbiddenException>(() => _customers.DeleteAsync(unused.Id, Ct));
        _permissions.IsAdministrator = true;
        await Assert.ThrowsAsync<BusinessRuleException>(() => _customers.DeleteAsync(used.Id, Ct));
        await _customers.DeleteAsync(unused.Id, Ct);
        Assert.Single(await _db.Customers.ToListAsync(Ct));
    }

    [Fact]
    public async Task Import_is_all_or_nothing_and_runs_once_per_request()
    {
        CustomerImportRow[] bad = [new(2, "Ok", "0912", null), new(3, "", null, null), new(4, "X", "phone?", null)];
        var check = await _customers.ValidateImportAsync(bad, Ct);
        Assert.Equal([3, 4], check.Errors.Select(e => e.RowNumber));
        Assert.False((await _customers.ImportAsync(new CustomerImportRequest(bad, Guid.NewGuid()), Ct)).IsValid);
        Assert.Empty(await _db.Customers.ToListAsync(Ct));

        // A mobile repeated in the file, or already taken by a customer, is an error too.
        await AddAsync("Existing", "0911111111");
        CustomerImportRow[] repeated = [new(2, "A", "0922222222", null), new(3, "B", "0922 222 222", null), new(4, "C", "+249911111111", null)];
        Assert.Equal([3, 4], (await _customers.ValidateImportAsync(repeated, Ct)).Errors.Select(e => e.RowNumber));

        var request = new CustomerImportRequest([new(2, "A", null, "Khartoum"), new(3, "B", "0912", null)], Guid.NewGuid());
        Assert.Equal(2, (await _customers.ImportAsync(request, Ct)).Imported);
        await _customers.ImportAsync(request, Ct); // sent twice
        Assert.Equal(3, await _db.Customers.CountAsync(Ct));
    }

    // ------------------------------------------------------------ overdue debt alert (plan 09 §8)

    private static readonly DateTime Now = new(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc);

    private Task InvoiceAsync(long customerId, long id, decimal amount, int daysAgo) =>
        PostAsync(customerId, CustomerEntryType.Invoice, id, amount, 0, Now.AddDays(-daysAgo));

    private Task PaymentAsync(long customerId, long id, decimal amount, int daysAgo) =>
        PostAsync(customerId, CustomerEntryType.DebtPayment, id, 0, amount, Now.AddDays(-daysAgo));

    private async Task SetAlertDaysAsync(int days) =>
        await _customers.UpdateSettingsAsync(new CustomerSettingsDto(days, (await _customers.GetSettingsAsync(Ct)).Version), Ct);

    [Fact]
    public async Task Payments_cover_the_oldest_invoices_first()
    {
        var c = await AddAsync("Customer");
        await InvoiceAsync(c.Id, 1, 100m, daysAgo: 60);
        await InvoiceAsync(c.Id, 2, 200m, daysAgo: 45);
        await InvoiceAsync(c.Id, 3, 500m, daysAgo: 5);   // recent: not overdue
        await PaymentAsync(c.Id, 4, 150m, daysAgo: 1);   // a recent payment still covers the oldest invoice

        // Default N = 30: invoice 1 is paid; 50 of invoice 2 (45 days old) is unpaid.
        var overdue = Assert.Single(await _customers.GetOverdueAsync(Ct));
        Assert.Equal((150m, 45, 650m), (overdue.Overdue.AmountSdg, overdue.Overdue.Days, overdue.BalanceSdg));
        Assert.Equal(new DateOnly(2026, 10, 31), overdue.Overdue.OldestUnpaidDate);

        var statement = await _customers.GetStatementAsync(c.Id, null, null, Ct);
        Assert.Equal(150m, statement.Overdue!.AmountSdg);
        Assert.Equal(30, statement.DebtAlertDays);
    }

    [Fact]
    public async Task A_customer_whose_old_invoices_are_paid_is_not_overdue()
    {
        var c = await AddAsync("Customer");
        await InvoiceAsync(c.Id, 1, 100m, daysAgo: 90);
        await InvoiceAsync(c.Id, 2, 300m, daysAgo: 10);
        await PaymentAsync(c.Id, 3, 100m, daysAgo: 80);  // exactly the old invoice
        await PostAsync(c.Id, CustomerEntryType.Return, 4, 0, 50m, Now.AddDays(-2));

        Assert.Empty(await _customers.GetOverdueAsync(Ct));
        Assert.Null((await _customers.GetStatementAsync(c.Id, null, null, Ct)).Overdue);
    }

    [Fact]
    public async Task Changing_N_changes_the_alerts_and_0_turns_them_off()
    {
        var a = await AddAsync("Older debt");
        var b = await AddAsync("Newer debt");
        await InvoiceAsync(a.Id, 1, 100m, daysAgo: 50);
        await InvoiceAsync(b.Id, 2, 100m, daysAgo: 20);

        Assert.Equal(["Older debt"], (await _customers.GetOverdueAsync(Ct)).Select(o => o.Name));
        await SetAlertDaysAsync(10);
        Assert.Equal(["Older debt", "Newer debt"], (await _customers.GetOverdueAsync(Ct)).Select(o => o.Name)); // most days first
        Assert.Contains(MedicalTrading.Contracts.ApiRoutes.Notifications.CustomerAlertsChangedEvent, _live.Published);

        await SetAlertDaysAsync(0);
        Assert.Empty(await _customers.GetOverdueAsync(Ct));
        await Assert.ThrowsAsync<ValidationException>(() => SetAlertDaysAsync(-1));
    }

    [Fact]
    public async Task Lookup_finds_by_name_or_phone_and_marks_overdue_customers()
    {
        var a = await AddAsync("صيدلية النور", "0912 111 222");
        await AddAsync("Al Noor Clinic", "0923000000");
        await InvoiceAsync(a.Id, 1, 100m, daysAgo: 40);

        var byPhone = Assert.Single(await _customers.LookupAsync("0912111222", Ct));
        Assert.Equal(40, byPhone.Overdue!.Days);
        var byName = Assert.Single(await _customers.LookupAsync("Noor", Ct));
        Assert.Null(byName.Overdue);
        Assert.Empty(await _customers.LookupAsync("  ", Ct));
    }
}
