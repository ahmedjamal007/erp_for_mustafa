using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Contracts.Customers;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Contracts.Suppliers;
using MedicalTrading.Contracts.Treasury;
using MedicalTrading.Domain.Customers;
using MedicalTrading.Domain.Notifications;
using MedicalTrading.Domain.Suppliers;
using MedicalTrading.Domain.Treasury;
using Microsoft.EntityFrameworkCore;
using static MedicalTrading.Tests.Suppliers.SupplierTestContext;
using Perm = MedicalTrading.Contracts.Security.Permissions;

namespace MedicalTrading.Tests.Suppliers;

public sealed class SupplierTests : IDisposable
{
    private readonly SupplierTestContext _t = new();

    public void Dispose() => _t.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ================================================================ suppliers

    [Fact]
    public async Task Supplier_codes_are_automatic_and_name_and_phone_are_unique()
    {
        await _t.SeedAsync();
        var first = await _t.Suppliers.GetAsync(await _t.SupplierAsync("شركة النيل", phone: "0912 345 678"), Ct);
        Assert.Equal("S000001", first.Code);

        await Assert.ThrowsAsync<ConflictException>(() => _t.SupplierAsync("شركة النيل"));
        await Assert.ThrowsAsync<ConflictException>(() => _t.SupplierAsync("Other", phone: "+0912-345-678"));
        Assert.Equal("S000002", (await _t.Suppliers.GetAsync(await _t.SupplierAsync("Other"), Ct)).Code);

        var import = await _t.Suppliers.ImportAsync(new SupplierImportRequest(
        [
            new SupplierImportRow(2, "Imported", "0999", null, null, "USD", "15"),
            new SupplierImportRow(3, "Other", null, null, null, null, null),
        ], Guid.NewGuid()), Ct);
        Assert.False(import.IsValid);
        Assert.Equal(3, Assert.Single(import.Errors).RowNumber);
    }

    // ================================================================ purchase invoices

    [Fact]
    public async Task A_purchase_invoice_brings_the_stock_in_and_raises_what_we_owe()
    {
        await _t.SeedAsync();
        var supplier = await _t.SupplierAsync(terms: 30);
        var product = await _t.ProductAsync(price: 100m);
        var requestId = Guid.NewGuid();

        // 10 pieces at 50 + 2 free, 10 % discount: total 450; the paid pieces cost 45, the free ones 0 (A6, P6).
        var invoice = await _t.InvoiceAsync(supplier, [Line(product, 10, 50m, bonus: 2)], discountType: DiscountTypeDto.Percent, discount: 10,
            requestId: requestId);

        Assert.Equal("PUR-2026-000001", invoice.InvoiceNo);
        Assert.Equal((500m, 50m, 450m, 450m, 450m), (invoice.Subtotal, invoice.DiscountAmount, invoice.Total, invoice.TotalSdg, invoice.Remaining));
        Assert.Equal(Today.AddDays(30), invoice.DueDate);
        Assert.True(invoice.CanEdit);
        Assert.Equal(45m, Assert.Single(invoice.Lines).UnitCostSdg);
        Assert.Equal(12, await _t.StockAsync(product));
        Assert.Equal(37.5m, (await _t.Db.StockBatches.SingleAsync(b => b.ProductId == product, Ct)).UnitCostSdg); // (10 × 45 + 2 × 0) / 12
        Assert.Equal((450m, 450m), (await _t.BalanceAsync(supplier), await _t.LedgerSumAsync(supplier)));

        // Sent twice (same request id): one invoice. The same paper twice, or a date in the future: refused.
        Assert.Equal(invoice.Id, (await _t.InvoiceAsync(supplier, [Line(product, 10, 50m)], requestId: requestId)).Id);
        await Assert.ThrowsAsync<ValidationException>(() => _t.InvoiceAsync(supplier, [Line(product, 1, 50m)]));
        await Assert.ThrowsAsync<ValidationException>(() => _t.InvoiceAsync(supplier, [Line(product, 1, 50m)], number: "S-101", date: Today.AddDays(1)));
        Assert.Equal(12, await _t.StockAsync(product));
    }

    [Fact]
    public async Task A_usd_invoice_uses_the_rate_of_its_date_and_paying_it_later_settles_it_exactly()
    {
        await _t.SeedAsync();
        var supplier = await _t.SupplierAsync(currency: CurrencyDto.Usd);
        var product = await _t.ProductAsync();

        // Dated 2026-12-10: the rate then was 450 → 20 USD = 9,000 SDG.
        var invoice = await _t.InvoiceAsync(supplier, [Line(product, 10, 2m)], currency: CurrencyDto.Usd, date: new DateOnly(2026, 12, 10));
        Assert.Equal((20m, OldRate, 9000m), (invoice.Total, invoice.ExchangeRate, invoice.TotalSdg));
        Assert.Equal(900m, Assert.Single(invoice.Lines).UnitCostSdg);

        // Paid today with 10,000 SDG (= 20 USD at 500): the invoice is paid and the balance is exactly zero.
        var payment = await _t.PayAsync(supplier, [Cash(10_000m)], [new AllocationInput(invoice.Id, 20m)]);
        Assert.Equal((10_000m, 9000m, 0m), (payment.ValueSdg, payment.LedgerSdg, payment.UnallocatedSdg));
        Assert.Equal((20m, 0m), ((await _t.Purchases.GetAsync(invoice.Id, Ct)).Paid, (await _t.Purchases.GetAsync(invoice.Id, Ct)).Remaining));
        Assert.Equal(0m, await _t.BalanceAsync(supplier));
        Assert.Equal(90_000m, await _t.CashBoxAsync());
        Assert.Contains("exchange difference 1,000.00", (await _t.Db.SupplierLedgerEntries.SingleAsync(e => e.EntryType == SupplierEntryType.Payment, Ct)).Description);
    }

    [Fact]
    public async Task Money_paid_with_a_back_dated_invoice_is_converted_at_the_invoice_rate()
    {
        await _t.SeedAsync();
        var supplier = await _t.SupplierAsync(currency: CurrencyDto.Usd);
        var product = await _t.ProductAsync();

        // Plan 12 §4.3 (Q9): dated 2026-12-10 (rate 450, today 500). 20 USD = 9,000 SDG at the invoice rate, so 9,000 SDG paid at once
        // settles it exactly (at today's rate it would have settled only 18 USD) and leaves no exchange difference.
        var invoice = await _t.InvoiceAsync(supplier, [Line(product, 10, 2m)], currency: CurrencyDto.Usd, date: new DateOnly(2026, 12, 10),
            payments: [Cash(9000m)]);

        Assert.Equal((20m, 20m, 0m), (invoice.Total, invoice.Paid, invoice.Remaining));
        var payment = await _t.Db.SupplierPayments.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((OldRate, 9000m, 9000m, 0m), (payment.ExchangeRate, payment.ValueSdg, payment.LedgerSdg, payment.UnallocatedSdg));
        Assert.Equal(0m, await _t.BalanceAsync(supplier));
        Assert.Equal(0m, await _t.LedgerSumAsync(supplier));
        Assert.Equal(91_000m, await _t.CashBoxAsync());
    }

    [Fact]
    public async Task The_invoice_screen_gets_the_rate_of_the_invoice_date()
    {
        await _t.SeedAsync();
        Assert.Equal(OldRate, (await _t.Purchases.GetRateAsync(new DateOnly(2026, 12, 10), Ct)).Rate);
        Assert.Equal(500m, (await _t.Purchases.GetRateAsync(Today, Ct)).Rate);
        Assert.Equal(500m, (await _t.Purchases.GetRateAsync(Today.AddDays(3), Ct)).Rate); // a future date: today's rate
        Assert.Null((await _t.Purchases.GetRateAsync(new DateOnly(2026, 11, 20), Ct)).Rate);
    }

    [Fact]
    public async Task Without_a_rate_for_its_date_a_usd_invoice_is_refused()
    {
        await _t.SeedAsync();
        var supplier = await _t.SupplierAsync();
        var product = await _t.ProductAsync();
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            _t.InvoiceAsync(supplier, [Line(product, 1, 2m)], currency: CurrencyDto.Usd, date: new DateOnly(2026, 11, 20)));
    }

    [Fact]
    public async Task Money_paid_with_the_invoice_settles_it_and_the_rest_stays_on_credit()
    {
        await _t.SeedAsync();
        var supplier = await _t.SupplierAsync();
        var product = await _t.ProductAsync();

        var invoice = await _t.InvoiceAsync(supplier, [Line(product, 10, 100m)], payments: [Cash(300m), Transfer(200m, _t.Pos.SdgAccountId)]);

        Assert.Equal((1000m, 500m, 500m), (invoice.Total, invoice.Paid, invoice.Remaining));
        Assert.Equal(500m, await _t.BalanceAsync(supplier));
        Assert.Equal(99_700m, await _t.CashBoxAsync());
        Assert.Equal(800m, await _t.AccountAsync(_t.Pos.SdgAccountId));
        var payment = Assert.Single(invoice.Settlements);
        Assert.Equal("SPAY-2026-000001", payment.PaymentNo);
    }

    [Fact]
    public async Task Paying_more_cash_than_the_cash_box_holds_is_refused()
    {
        await _t.SeedAsync();
        var supplier = await _t.SupplierAsync();
        var product = await _t.ProductAsync();
        await Assert.ThrowsAsync<ValidationException>(() => _t.InvoiceAsync(supplier, [Line(product, 10, 100m)], payments: [Cash(100_001m)]));
        Assert.Equal(0, await _t.StockAsync(product));
        Assert.Equal(0m, await _t.BalanceAsync(supplier));
    }

    [Fact]
    public async Task Paying_with_the_invoice_or_changing_selling_prices_needs_its_permission()
    {
        await _t.SeedAsync();
        var supplier = await _t.SupplierAsync();
        var product = await _t.ProductAsync(price: 100m);
        _t.Only(Perm.Suppliers.View, Perm.Purchases.InvoicesCreate);

        await Assert.ThrowsAsync<ForbiddenException>(() => _t.InvoiceAsync(supplier, [Line(product, 1, 50m)], payments: [Cash(50m)]));
        await Assert.ThrowsAsync<ValidationException>(() => _t.InvoiceAsync(supplier, [Line(product, 1, 50m, newRetail: 120m)]));

        _t.Only(Perm.Suppliers.View, Perm.Purchases.InvoicesCreate, Perm.Inventory.ProductsManage);
        await _t.InvoiceAsync(supplier, [Line(product, 1, 50m, newRetail: 120m)]);
        Assert.Equal(120m, (await _t.Db.Products.AsNoTracking().SingleAsync(p => p.Id == product, Ct)).RetailPriceSdg);
        Assert.Equal((100m, 120m), await _t.Db.ProductPriceChanges.Select(c => ValueTuple.Create(c.OldPriceSdg, c.NewPriceSdg)).SingleAsync(Ct));
    }

    [Fact]
    public async Task An_untouched_invoice_can_be_edited_until_its_pieces_are_sold()
    {
        await _t.SeedAsync();
        var supplier = await _t.SupplierAsync();
        var product = await _t.ProductAsync(price: 100m);
        var invoice = await _t.InvoiceAsync(supplier, [Line(product, 10, 50m)]);

        var edited = await _t.Purchases.UpdateAsync(invoice.Id, Edit(invoice, [Line(product, 8, 50m)]), Ct);

        Assert.Equal(400m, edited.Total);
        Assert.Equal(8, await _t.StockAsync(product));
        Assert.Equal((400m, 400m), (await _t.BalanceAsync(supplier), await _t.LedgerSumAsync(supplier)));
        Assert.Equal(SupplierEntryType.InvoiceChanged, (await _t.Db.SupplierLedgerEntries.OrderBy(e => e.Id).LastAsync(Ct)).EntryType);
        await Assert.ThrowsAsync<ConflictException>(() => _t.Purchases.UpdateAsync(invoice.Id, Edit(invoice, [Line(product, 9, 50m)]), Ct));

        // One piece is sold: the invoice is locked (a purchase return is the way then).
        var customer = await _t.Pos.CustomerAsync();
        await _t.Pos.ConfirmAsync(await _t.Pos.DraftAsync(customer, [Sales.SalesTestContext.Line(product, 1)], [Sales.SalesTestContext.Cash(100)]));
        var locked = await _t.Purchases.GetAsync(invoice.Id, Ct);
        Assert.False(locked.CanEdit);
        Assert.Contains("INV-2026-000001", locked.LockedReason);
        await Assert.ThrowsAsync<BusinessRuleException>(() => _t.Purchases.UpdateAsync(invoice.Id, Edit(locked, [Line(product, 8, 40m)]), Ct));
        await Assert.ThrowsAsync<BusinessRuleException>(() => _t.Purchases.CancelAsync(invoice.Id, new CancelPurchaseInvoiceRequest(null, locked.Version), Ct));
    }

    [Fact]
    public async Task Cancelling_takes_the_stock_back_and_what_was_paid_becomes_credit()
    {
        await _t.SeedAsync();
        var supplier = await _t.SupplierAsync();
        var product = await _t.ProductAsync();
        var invoice = await _t.InvoiceAsync(supplier, [Line(product, 10, 50m)], payments: [Cash(200m)]);

        var cancelled = await _t.Purchases.CancelAsync(invoice.Id, new CancelPurchaseInvoiceRequest("wrong supplier", invoice.Version), Ct);

        Assert.Equal((PurchaseInvoiceStatusDto.Cancelled, 0m), (cancelled.Status, cancelled.Paid));
        Assert.Equal(0, await _t.StockAsync(product));
        Assert.Equal(-200m, await _t.BalanceAsync(supplier)); // the supplier owes us the 200 paid
        Assert.Equal(200m, (await _t.Db.SupplierPayments.SingleAsync(Ct)).UnallocatedSdg);

        // The credit settles the next invoice by itself; the same paper number can be entered again once cancelled.
        var next = await _t.InvoiceAsync(supplier, [Line(product, 6, 50m)]);
        Assert.Equal((300m, 200m, 100m), (next.Total, next.Paid, next.Remaining));
        Assert.Equal(100m, await _t.BalanceAsync(supplier));
        Assert.Equal(0m, (await _t.Db.SupplierPayments.SingleAsync(Ct)).UnallocatedSdg);
    }

    [Fact]
    public async Task Attachments_accept_pdf_jpg_and_png_only()
    {
        await _t.SeedAsync();
        var supplier = await _t.SupplierAsync();
        var invoice = await _t.InvoiceAsync(supplier, [Line(await _t.ProductAsync(), 1, 5m)]);
        byte[] pdf = [.. "%PDF-1.7 test"u8];

        var added = await _t.Purchases.AddAttachmentAsync(invoice.Id, new UploadAttachmentRequest("scan.pdf", "application/pdf", pdf), Ct);
        Assert.Equal(pdf, (await _t.Purchases.GetAttachmentAsync(added.Id, Ct)).Content);
        await Assert.ThrowsAsync<ValidationException>(() =>
            _t.Purchases.AddAttachmentAsync(invoice.Id, new UploadAttachmentRequest("virus.pdf", "application/pdf", [0x4D, 0x5A, 0x90, 0x00, 0x03]), Ct));
        await Assert.ThrowsAsync<ValidationException>(() =>
            _t.Purchases.AddAttachmentAsync(invoice.Id, new UploadAttachmentRequest("a.txt", "text/plain", [.. "hello"u8]), Ct));
        Assert.Single((await _t.Purchases.GetAsync(invoice.Id, Ct)).Attachments);
        await _t.Purchases.DeleteAttachmentAsync(added.Id, Ct);
        Assert.Empty((await _t.Purchases.GetAsync(invoice.Id, Ct)).Attachments);
    }

    // ================================================================ supplier payments

    [Fact]
    public async Task A_payment_settles_the_chosen_invoices_then_the_oldest_and_keeps_the_rest_as_credit()
    {
        await _t.SeedAsync();
        var supplier = await _t.SupplierAsync();
        var product = await _t.ProductAsync();
        var a = await _t.InvoiceAsync(supplier, [Line(product, 10, 100m)], number: "A", date: Today.AddDays(-10)); // 1,000
        var b = await _t.InvoiceAsync(supplier, [Line(product, 20, 100m)], number: "B", date: Today.AddDays(-5));  // 2,000

        // The user ticks B for 500: A stays unpaid.
        await _t.PayAsync(supplier, [Cash(500m)], [new AllocationInput(b.Id, 500m)]);
        Assert.Equal((0m, 500m), ((await _t.Purchases.GetAsync(a.Id, Ct)).Paid, (await _t.Purchases.GetAsync(b.Id, Ct)).Paid));

        // 3,000 without choosing: A (1,000), the rest of B (1,500), and 500 stays as credit.
        var payment = await _t.PayAsync(supplier, [Transfer(3000m, _t.Pos.SdgAccountId)]);
        Assert.Equal(500m, payment.UnallocatedSdg);
        Assert.Equal([a.InvoiceNo, b.InvoiceNo], payment.Allocations.Select(x => x.InvoiceNo));
        Assert.Equal(-500m, await _t.BalanceAsync(supplier));
        Assert.Equal(-2000m, await _t.AccountAsync(_t.Pos.SdgAccountId));

        // Choosing more than an invoice still owes is refused.
        await Assert.ThrowsAsync<ValidationException>(() => _t.PayAsync(supplier, [Cash(100m)], [new AllocationInput(a.Id, 1m)]));

        // The next invoice takes the credit.
        var c = await _t.InvoiceAsync(supplier, [Line(product, 3, 100m)], number: "C");
        Assert.Equal((300m, 0m), (c.Paid, c.Remaining));
        Assert.Equal(-200m, await _t.BalanceAsync(supplier));
        Assert.Equal(await _t.LedgerSumAsync(supplier), await _t.BalanceAsync(supplier));
    }

    [Fact]
    public async Task Payment_dates_may_be_in_the_past_but_not_in_the_future()
    {
        await _t.SeedAsync();
        var supplier = await _t.SupplierAsync();
        await Assert.ThrowsAsync<ValidationException>(() => _t.PayAsync(supplier, [Cash(10m)], date: Today.AddDays(1)));
        await Assert.ThrowsAsync<ValidationException>(() => _t.PayAsync(supplier, [Transfer(1m, _t.Pos.UsdAccountId)])); // SDG from a USD account

        var past = await _t.PayAsync(supplier, [Cash(10m)], date: Today.AddDays(-3));
        Assert.Equal(OldRate, past.ExchangeRate);
    }

    [Fact]
    public async Task Usd_cash_leaves_the_usd_cash_box_and_is_refused_when_the_box_has_too_little()
    {
        await _t.SeedAsync();
        var supplier = await _t.SupplierAsync();
        static SupplierPaymentPartInput UsdCash(decimal amount) => new(PaymentMethodDto.Cash, CurrencyDto.Usd, amount, null, null, null, null, null);

        // Plan 12 §3b: the USD box starts empty, so USD cash is refused and nothing moves.
        await Assert.ThrowsAsync<ValidationException>(() => _t.PayAsync(supplier, [UsdCash(1m)]));
        (await _t.Db.CashBoxes.SingleAsync(b => b.Id == CashBox.UsdId, Ct)).Balance = 10m;
        await _t.Db.SaveChangesAsync(Ct);
        await Assert.ThrowsAsync<ValidationException>(() => _t.PayAsync(supplier, [UsdCash(11m)]));

        var payment = await _t.PayAsync(supplier, [UsdCash(2m)]);

        Assert.Equal(2m * 500m, payment.ValueSdg); // today's rate
        Assert.Equal((8m, 100_000m), (await _t.CashBoxAsync(CashBox.UsdId), await _t.CashBoxAsync()));
        Assert.Equal(-1000m, await _t.BalanceAsync(supplier));
        var movement = await _t.Db.TreasuryMovements.SingleAsync(m => m.AccountKind == TreasuryAccountKind.CashBox, Ct);
        Assert.Equal((CashBox.UsdId, Currency.Usd, -2m, 8m), (movement.AccountId, movement.Currency, movement.Amount, movement.BalanceAfter));
    }

    [Fact]
    public async Task Our_cheque_lowers_the_balance_at_once_and_leaves_the_bank_only_when_it_clears()
    {
        await _t.SeedAsync();
        var supplier = await _t.SupplierAsync();
        var product = await _t.ProductAsync();
        var invoice = await _t.InvoiceAsync(supplier, [Line(product, 10, 100m)]);

        var payment = await _t.PayAsync(supplier, [OurCheque(1000m, _t.Pos.SdgAccountId, "000123", Today.AddDays(5))]);
        Assert.Equal(ChequeStatusDto.Pending, Assert.Single(payment.Parts).ChequeStatus);
        Assert.Equal(0m, await _t.BalanceAsync(supplier));
        Assert.Equal(1000m, await _t.AccountAsync(_t.Pos.SdgAccountId));
        await Assert.ThrowsAsync<ValidationException>(() => _t.PayAsync(supplier, [OurCheque(5m, _t.Pos.SdgAccountId, "000123")])); // P10

        var cheque = (await _t.Payments.SearchChequesAsync(new OutgoingChequeQuery(), Ct)).Items.Single();
        // Dated after today: clearing early asks for confirmation.
        await Assert.ThrowsAsync<BusinessRuleException>(() => _t.Payments.ClearChequeAsync(cheque.Id, new ClearChequeRequest(null, false, cheque.Version), Ct));
        var cleared = await _t.Payments.ClearChequeAsync(cheque.Id, new ClearChequeRequest(null, true, cheque.Version), Ct);

        Assert.Equal(ChequeStatusDto.Cleared, cleared.Status);
        Assert.Equal(0m, await _t.AccountAsync(_t.Pos.SdgAccountId));
        Assert.Equal(0m, await _t.BalanceAsync(supplier));
        Assert.Equal(0m, (await _t.Purchases.GetAsync(invoice.Id, Ct)).Remaining);
        await Assert.ThrowsAsync<BusinessRuleException>(() => _t.Payments.BounceChequeAsync(cheque.Id, new BounceChequeRequest(null, cleared.Version), Ct));
    }

    [Fact]
    public async Task A_bounced_cheque_of_ours_puts_the_debt_back_and_the_invoice_is_unpaid_again()
    {
        await _t.SeedAsync();
        var supplier = await _t.SupplierAsync();
        var product = await _t.ProductAsync();
        var invoice = await _t.InvoiceAsync(supplier, [Line(product, 10, 100m)]);
        await _t.PayAsync(supplier, [Cash(400m), OurCheque(600m, _t.Pos.SdgAccountId, "000777")]);
        Assert.Equal(0m, await _t.BalanceAsync(supplier));

        var cheque = (await _t.Payments.SearchChequesAsync(new OutgoingChequeQuery { Status = ChequeStatusDto.Pending }, Ct)).Items.Single();
        var bounced = await _t.Payments.BounceChequeAsync(cheque.Id, new BounceChequeRequest("no funds", cheque.Version), Ct);

        Assert.Equal(ChequeStatusDto.Bounced, bounced.Status);
        Assert.Equal(600m, await _t.BalanceAsync(supplier));
        Assert.Equal((400m, 600m), ((await _t.Purchases.GetAsync(invoice.Id, Ct)).Paid, (await _t.Purchases.GetAsync(invoice.Id, Ct)).Remaining));
        Assert.Equal(await _t.LedgerSumAsync(supplier), await _t.BalanceAsync(supplier));
        Assert.Equal(1000m, await _t.AccountAsync(_t.Pos.SdgAccountId)); // the bank never paid it
    }

    [Fact]
    public async Task The_voucher_is_counted_and_reprints_are_copies()
    {
        await _t.SeedAsync();
        var supplier = await _t.SupplierAsync();
        var invoice = await _t.InvoiceAsync(supplier, [Line(await _t.ProductAsync(), 10, 100m)]);
        var payment = await _t.PayAsync(supplier, [Cash(250m)]);

        Assert.False((await _t.Payments.PrintAsync(payment.Id, preview: true, Ct)).IsCopy);
        var first = await _t.Payments.PrintAsync(payment.Id, preview: false, Ct);
        Assert.False(first.IsCopy);
        Assert.Equal((VoucherKindDto.SupplierPayment, 250m, 1000m, 750m), (first.Kind, first.AmountSdg, first.BalanceBeforeSdg, first.BalanceAfterSdg));
        Assert.Contains(invoice.InvoiceNo, Assert.Single(first.Settles));
        Assert.True((await _t.Payments.PrintAsync(payment.Id, preview: false, Ct)).IsCopy);
    }

    // ================================================================ statement, reminders

    [Fact]
    public async Task The_statement_shows_the_opening_balance_and_every_movement()
    {
        await _t.SeedAsync();
        var supplier = await _t.SupplierAsync();
        var product = await _t.ProductAsync();
        await _t.InvoiceAsync(supplier, [Line(product, 10, 100m)], number: "OLD", date: Today.AddDays(-10));
        _t.Clock.UtcNow = _t.Clock.UtcNow.AddDays(1);
        await _t.InvoiceAsync(supplier, [Line(product, 5, 100m)], number: "NEW", date: Today.AddDays(1));
        await _t.PayAsync(supplier, [Cash(700m)], date: Today.AddDays(1));

        var statement = await _t.Suppliers.GetStatementAsync(supplier, Today.AddDays(1), Today.AddDays(1), Ct);

        Assert.Equal((1000m, 500m, 700m, 800m), (statement.OpeningBalanceSdg, statement.TotalCreditSdg, statement.TotalDebitSdg, statement.ClosingBalanceSdg));
        Assert.Equal([SupplierEntryTypeDto.Invoice, SupplierEntryTypeDto.Payment], statement.Lines.Select(l => l.EntryType));
        Assert.Equal("NEW", Assert.Single(statement.Invoices).SupplierInvoiceNo);
    }

    [Fact]
    public async Task Invoices_due_soon_or_overdue_raise_one_reminder_a_day()
    {
        await _t.SeedAsync();
        var supplier = await _t.SupplierAsync(terms: 0);
        var product = await _t.ProductAsync();
        await _t.InvoiceAsync(supplier, [Line(product, 1, 100m)], number: "LATE", date: Today.AddDays(-2), due: Today.AddDays(-1));
        await _t.InvoiceAsync(supplier, [Line(product, 1, 100m)], number: "SOON", due: Today.AddDays(2));
        await _t.InvoiceAsync(supplier, [Line(product, 1, 100m)], number: "LATER", due: Today.AddDays(20));

        await _t.Pos.Inv.Alerts.RunAsync(Ct);
        await _t.Pos.Inv.Alerts.RunAsync(Ct);

        var reminder = await _t.Db.Notifications.SingleAsync(n => n.Type == NotificationType.SupplierInvoicesDue, Ct);
        Assert.Equal(NotificationSeverity.Critical, reminder.Severity);
        var list = await _t.Suppliers.SearchAsync(new SupplierQuery { DueOnly = true }, Ct);
        Assert.Equal((100m, 100m), (Assert.Single(list.Items).DueSoonSdg, list.Items[0].OverdueSdg));
    }

    // ================================================================ customer debt payments (plan 11 §5b)

    private async Task<long> CustomerOwingAsync(decimal amount)
    {
        var customer = await _t.Pos.CustomerAsync();
        var (product, _) = await _t.Pos.StockedProductAsync(price: amount, quantity: 5);
        await _t.Pos.ConfirmAsync(await _t.Pos.DraftAsync(customer, [Sales.SalesTestContext.Line(product, 1)]));
        return customer;
    }

    private CustomerPaymentPartInput CustomerCheque(decimal amount, string number) =>
        new(PaymentMethodDto.Cheque, CurrencyDto.Sdg, amount, _t.Pos.SdgAccountId, _t.Pos.BankId, number, "TRX-C", Today.AddDays(10), null);

    [Fact]
    public async Task A_customer_pays_the_debt_with_cash_now_and_a_cheque_when_it_clears()
    {
        await _t.SeedAsync();
        var customer = await CustomerOwingAsync(1000m);
        var debt = await _t.CustomerPayments.GetDebtAsync(customer, Ct);
        Assert.Equal((1000m, 1000m, 2m), (debt.BalanceSdg, debt.MaxPaymentSdg, debt.BalanceUsd));
        Assert.Equal(1000m, Assert.Single(debt.OpenInvoices).OpenSdg);

        var payment = await _t.CustomerPayments.CreateAsync(new CreateCustomerPaymentRequest(customer, null,
            [new CustomerPaymentPartInput(PaymentMethodDto.Cash, CurrencyDto.Sdg, 300m, null, null, null, null, null, null), CustomerCheque(500m, "555")],
            Guid.NewGuid()), Ct);

        Assert.Equal("RCP-2026-000001", payment.PaymentNo);
        Assert.Equal((800m, 300m, 1000m, 700m), (payment.AmountSdg, payment.CreditedSdg, payment.BalanceBeforeSdg, payment.BalanceAfterSdg));
        Assert.Equal(100_300m, await _t.CashBoxAsync());
        debt = await _t.CustomerPayments.GetDebtAsync(customer, Ct);
        Assert.Equal((700m, 500m, 200m), (debt.BalanceSdg, debt.PendingChequesSdg, debt.MaxPaymentSdg));
        Assert.Equal(700m, Assert.Single(debt.OpenInvoices).OpenSdg);

        // P11: never more than is owed (counting the pending cheque).
        await Assert.ThrowsAsync<BusinessRuleException>(() => _t.CustomerPayments.CreateAsync(new CreateCustomerPaymentRequest(customer, null,
            [new CustomerPaymentPartInput(PaymentMethodDto.Cash, CurrencyDto.Sdg, 201m, null, null, null, null, null, null)], Guid.NewGuid()), Ct));

        var cheque = (await _t.Pos.Treasury.GetChequesAsync(new ChequeQuery(), Ct)).Items.Single();
        Assert.Equal(payment.PaymentNo, cheque.PaymentNo);
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            _t.CustomerPayments.ClearChequeAsync(cheque.Id, new ClearChequeRequest(null, false, cheque.Version), Ct)); // before its date
        var cleared = await _t.CustomerPayments.ClearChequeAsync(cheque.Id, new ClearChequeRequest(null, true, cheque.Version), Ct);

        Assert.Equal(ChequeStatusDto.Cleared, cleared.Status);
        Assert.Equal(200m, (await _t.Db.Customers.AsNoTracking().SingleAsync(c => c.Id == customer, Ct)).BalanceSdg);
        Assert.Equal(1500m, await _t.AccountAsync(_t.Pos.SdgAccountId));
        Assert.Equal(CustomerEntryType.ChequeCleared, (await _t.Db.CustomerLedgerEntries.OrderBy(e => e.Id).LastAsync(Ct)).EntryType);

        var receipt = await _t.CustomerPayments.PrintAsync(payment.Id, preview: false, Ct);
        Assert.Contains("خاضع لصرف الشيك", receipt.Lines[1].Details);
    }

    [Fact]
    public async Task Dollars_paid_on_a_debt_go_into_the_usd_cash_box_and_lower_the_debt_at_todays_rate()
    {
        await _t.SeedAsync();
        var customer = await CustomerOwingAsync(1000m); // 2 USD at 500

        var payment = await _t.CustomerPayments.CreateAsync(new CreateCustomerPaymentRequest(customer, null,
            [new CustomerPaymentPartInput(PaymentMethodDto.Cash, CurrencyDto.Usd, 1m, null, null, null, null, null, null)], Guid.NewGuid()), Ct);

        // Plan 12 §3b: 1 USD at today's rate (500) = 500 SDG off the debt; the dollar is in the USD box, the SDG box is untouched.
        Assert.Equal((500m, 500m, 500m), (payment.AmountSdg, payment.CreditedSdg, payment.BalanceAfterSdg));
        Assert.Equal((CurrencyDto.Usd, 1m, 500m), (payment.Parts[0].Currency, payment.Parts[0].Amount, payment.Parts[0].AmountSdg));
        Assert.Equal((1m, 100_000m), (await _t.CashBoxAsync(CashBox.UsdId), await _t.CashBoxAsync()));
        var debt = await _t.CustomerPayments.GetDebtAsync(customer, Ct);
        Assert.Equal((500m, 1m), (debt.BalanceSdg, debt.BalanceUsd));
    }

    [Fact]
    public async Task A_bounced_pos_cheque_leaves_the_debt_and_reopens_the_invoice()
    {
        await _t.SeedAsync();
        var customer = await _t.Pos.CustomerAsync();
        var (product, _) = await _t.Pos.StockedProductAsync(price: 500m);
        var invoice = await _t.Pos.ConfirmAsync(await _t.Pos.DraftAsync(customer, [Sales.SalesTestContext.Line(product, 1)], [_t.Pos.Cheque(500m, "888")]));
        Assert.Equal((500m, 0m), (invoice.PaidSdg, invoice.RemainingSdg));

        var cheque = (await _t.Pos.Treasury.GetChequesAsync(new ChequeQuery(), Ct)).Items.Single();
        var bounced = await _t.CustomerPayments.BounceChequeAsync(cheque.Id, new BounceChequeRequest("returned", cheque.Version), Ct);

        Assert.Equal(ChequeStatusDto.Bounced, bounced.Status);
        var after = await _t.Db.SalesInvoices.AsNoTracking().SingleAsync(i => i.Id == invoice.Id, Ct);
        Assert.Equal((0m, 500m), (after.PaidSdg, after.RemainingSdg));
        Assert.Equal(500m, (await _t.Db.Customers.AsNoTracking().SingleAsync(c => c.Id == customer, Ct)).BalanceSdg);
        await Assert.ThrowsAsync<BusinessRuleException>(() =>
            _t.CustomerPayments.ClearChequeAsync(cheque.Id, new ClearChequeRequest(null, true, bounced.Version), Ct));
    }

    [Fact]
    public async Task The_cash_customer_and_cheque_actions_without_permission_are_refused()
    {
        await _t.SeedAsync();
        await Assert.ThrowsAsync<BusinessRuleException>(() => _t.CustomerPayments.CreateAsync(new CreateCustomerPaymentRequest(_t.Pos.CashCustomerId, null,
            [new CustomerPaymentPartInput(PaymentMethodDto.Cash, CurrencyDto.Sdg, 1m, null, null, null, null, null, null)], Guid.NewGuid()), Ct));

        var customer = await CustomerOwingAsync(100m);
        await _t.CustomerPayments.CreateAsync(new CreateCustomerPaymentRequest(customer, null, [CustomerCheque(100m, "1")], Guid.NewGuid()), Ct);
        var cheque = (await _t.Pos.Treasury.GetChequesAsync(new ChequeQuery(), Ct)).Items.Single();
        _t.Only(Perm.Customers.PaymentsReceive);
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            _t.CustomerPayments.ClearChequeAsync(cheque.Id, new ClearChequeRequest(null, true, cheque.Version), Ct));
    }
}
