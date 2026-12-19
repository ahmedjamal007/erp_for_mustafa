using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Application.Sales;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Contracts.Treasury;
using MedicalTrading.Domain.Customers;
using MedicalTrading.Domain.Inventory;
using MedicalTrading.Domain.Treasury;
using Microsoft.EntityFrameworkCore;
using static MedicalTrading.Tests.Sales.SalesTestContext;

namespace MedicalTrading.Tests.Sales;

public sealed class SalesTests : IDisposable
{
    private readonly SalesTestContext _t = new();

    public void Dispose() => _t.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<int> StockAsync(long productId) =>
        await _t.Db.StockBatches.Where(b => b.ProductId == productId).SumAsync(b => b.QuantityOnHand, Ct);

    [Fact]
    public async Task Confirming_moves_stock_money_and_the_customer_account_together()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, batch) = await _t.StockedProductAsync(price: 100m, quantity: 10, cost: 60m);

        // 3 pieces + 1 bonus at 100, 10 % discount → net 270; cash 200 + transfer 50 → 20 on account.
        var draft = await _t.DraftAsync(customer, [Line(product, 3, bonus: 1)], [Cash(200), Transfer(50, _t.SdgAccountId)], DiscountTypeDto.Percent, 10);
        Assert.Equal((300m, 30m, 270m, 20m), (draft.Totals.SubtotalSdg, draft.Totals.DiscountSdg, draft.Totals.NetSdg, draft.Totals.RemainingSdg));
        Assert.DoesNotContain(draft.Warnings, w => w.Blocking);

        var invoice = await _t.ConfirmAsync(draft);

        Assert.Equal("INV-2026-000001", invoice.InvoiceNo);
        Assert.Equal((270m, 250m, 20m, 0m), (invoice.NetSdg, invoice.PaidSdg, invoice.RemainingSdg, invoice.ChangeSdg));
        Assert.Equal((0m, 20m), (invoice.CustomerBalanceBeforeSdg, invoice.CustomerBalanceAfterSdg));
        var line = Assert.Single(invoice.Lines);
        Assert.Equal((3, 1, 300m), (line.Quantity, line.BonusQuantity, line.LineTotalSdg));
        Assert.Equal(6, await StockAsync(product));                                   // 10 − 3 − 1 bonus
        Assert.Equal(-4, await _t.Db.StockMovements.Where(m => m.DocumentType == SalesService.StockDocumentType && m.BatchId == batch)
            .SumAsync(m => m.Quantity, Ct));

        var entries = await _t.Db.CustomerLedgerEntries.Where(e => e.CustomerId == customer).OrderBy(e => e.Id).ToListAsync(Ct);
        Assert.Equal([(CustomerEntryType.Invoice, 270m, 0m), (CustomerEntryType.InvoicePayment, 0m, 250m)],
            entries.Select(e => (e.EntryType, e.DebitSdg, e.CreditSdg)));
        Assert.Equal(200m, (await _t.Treasury.GetCashBoxesAsync(Ct)).Single(b => b.Id == CashBox.MainId).Balance);
        Assert.Equal(1050m, (await _t.Treasury.GetBankAccountsAsync(false, Ct)).Single(a => a.Id == _t.SdgAccountId).Balance);

        // The draft is closed and no longer listed.
        Assert.Empty(await _t.Sales.GetDraftsAsync(false, Ct));
    }

    [Fact]
    public async Task Dollars_go_into_the_usd_cash_box_and_the_change_comes_out_of_the_sdg_box()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, _) = await _t.StockedProductAsync(price: 150m);
        await _t.ConfirmAsync(await _t.DraftAsync(customer, [Line(product, 4)], [Cash(600)])); // the SDG box has 600

        var invoice = await _t.ConfirmAsync(await _t.DraftAsync(customer, [Line(product, 2)], [Cash(1, CurrencyDto.Usd)]));

        // Plan 12 §3b: 1 USD (= 500 SDG) for 300 SDG → the dollar goes into the USD box, the 200 SDG change leaves the SDG box.
        Assert.Equal((300m, 200m, 0m), (invoice.NetSdg, invoice.ChangeSdg, invoice.RemainingSdg));
        var boxes = await _t.Treasury.GetCashBoxesAsync(Ct);
        Assert.Equal((400m, 1m), (boxes.Single(b => b.Id == CashBox.MainId).Balance, boxes.Single(b => b.Id == CashBox.UsdId).Balance));
        Assert.Equal(CurrencyDto.Usd, (await _t.Treasury.GetCashBoxMovementsAsync(CashBox.UsdId, new(), Ct)).Items.Single().Currency);
        Assert.Equal(0m, (await _t.Db.Customers.FindAsync([customer], Ct))!.BalanceSdg);
    }

    [Fact]
    public async Task Confirming_twice_returns_the_same_invoice_and_a_stale_version_is_refused()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, _) = await _t.StockedProductAsync();
        var draft = await _t.DraftAsync(customer, [Line(product, 2)], [Cash(200)]);

        await Assert.ThrowsAsync<ConflictException>(() => _t.Sales.ConfirmAsync(draft.Id, new ConfirmDraftRequest(draft.Version - 1), Ct));
        var first = await _t.ConfirmAsync(draft);
        var again = await _t.ConfirmAsync(draft); // double click / retry after a lost answer

        Assert.Equal(first.Id, again.Id);
        Assert.Equal(1, await _t.Db.SalesInvoices.CountAsync(Ct));
        Assert.Equal(8, await StockAsync(product));
        await Assert.ThrowsAsync<BusinessRuleException>(() => _t.Sales.SaveDraftAsync(draft.Id,
            new SaveDraftRequest(customer, DiscountTypeDto.None, 0, null, [Line(product, 5)], [], draft.Version + 1), Ct));
    }

    [Fact]
    public async Task Batches_are_used_earliest_expiry_first_skipping_expired_ones_and_a_chosen_batch_goes_first()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var product = (await _t.Inv.ProductAsync("Gloves", 10m)).Id;
        var old = await _t.ReceiveAsync(product, 5, 4m, new DateOnly(2027, 1, 1), "OLD");
        var early = await _t.ReceiveAsync(product, 2, 4m, new DateOnly(2027, 3, 1), "EARLY");
        var late = await _t.ReceiveAsync(product, 10, 4m, new DateOnly(2028, 1, 1), "LATE");
        _t.Clock.UtcNow = new DateTime(2027, 2, 1, 9, 0, 0, DateTimeKind.Utc); // OLD has expired

        var draft = await _t.DraftAsync(customer, [Line(product, 5)], [Cash(50)]);
        Assert.Equal([("EARLY", 2), ("LATE", 3)], draft.Lines[0].Allocation.Select(a => (a.BatchNo, a.Pieces)));
        var invoice = await _t.ConfirmAsync(draft);
        Assert.Equal([("EARLY", 2, 20m), ("LATE", 3, 30m)], invoice.Lines.Select(l => (l.BatchNo, l.Quantity, l.LineTotalSdg)));
        Assert.Equal("INV-2027-000001", invoice.InvoiceNo);

        // Choosing a batch (even the expired one) takes it first, with a warning that does not block.
        var chosen = await _t.DraftAsync(customer, [Line(product, 3, batchId: old)], [Cash(30)]);
        Assert.Equal([("OLD", 3)], chosen.Lines[0].Allocation.Select(a => (a.BatchNo, a.Pieces)));
        Assert.Contains(chosen.Warnings, w => w.Code == "ExpiredBatch" && !w.Blocking);
        await _t.ConfirmAsync(chosen);
        Assert.Equal((2, 0, 7), (
            (await _t.Db.StockBatches.FindAsync([old], Ct))!.QuantityOnHand,
            (await _t.Db.StockBatches.FindAsync([early], Ct))!.QuantityOnHand,
            (await _t.Db.StockBatches.FindAsync([late], Ct))!.QuantityOnHand));
    }

    [Fact]
    public async Task Only_sellable_stock_counts_as_available_and_an_emptied_chosen_batch_falls_back_to_automatic()
    {
        // The client's case: CBC had a new batch (sold out on another invoice) and 100 pieces in an expired batch.
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var product = (await _t.Inv.ProductAsync("CBC", 10m)).Id;
        await _t.ReceiveAsync(product, 100, 4m, new DateOnly(2027, 1, 1), "OLD");
        var fresh = await _t.ReceiveAsync(product, 5, 4m, new DateOnly(2028, 1, 1), "NEW");
        _t.Clock.UtcNow = new DateTime(2027, 2, 1, 9, 0, 0, DateTimeKind.Utc); // OLD has expired

        var pinned = await _t.DraftAsync(customer, [Line(product, 2, batchId: fresh)], [Cash(20)]);
        await _t.ConfirmAsync(await _t.DraftAsync(customer, [Line(product, 5)], [Cash(50)])); // NEW is sold out elsewhere

        var found = Assert.Single(await _t.Sales.SearchProductsAsync("CBC", Ct));
        Assert.Equal((0, 100), (found.AvailableQty, found.ExpiredQty));
        Assert.DoesNotContain(await _t.Sales.GetBatchesAsync(product, Ct), b => b.Id == fresh); // empty batches are not offered

        var line = (await _t.Sales.GetDraftAsync(pinned.Id, Ct)).Lines[0];
        Assert.Equal((null, 0, 100, 2), (line.BatchId, line.AvailableQty, line.ExpiredQty, line.Shortage));
        var draft = await _t.Sales.GetDraftAsync(pinned.Id, Ct);
        Assert.Contains(draft.Warnings, w => w.Code == "NotEnoughStock" && w.Blocking);
        Assert.Contains(draft.Warnings, w => w.Code == "OnlyExpiredLeft" && !w.Blocking && w.Args![1] == "100");
    }

    [Fact]
    public async Task Stock_never_goes_below_zero()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, _) = await _t.StockedProductAsync(quantity: 3);

        var draft = await _t.DraftAsync(customer, [Line(product, 3, bonus: 1)], [Cash(300)]);
        var warning = Assert.Single(draft.Warnings, w => w.Code == "NotEnoughStock");
        Assert.True(warning.Blocking);
        Assert.Equal(["Syringe 5ml", "4", "3"], warning.Args);
        await Assert.ThrowsAsync<BusinessRuleException>(() => _t.ConfirmAsync(draft));
        Assert.Equal(3, await StockAsync(product));
    }

    [Fact]
    public async Task Discount_above_the_role_limit_and_a_price_change_without_permission_are_refused()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, _) = await _t.StockedProductAsync(price: 100m);
        _t.UseCashier();

        var tooMuch = await _t.DraftAsync(customer, [Line(product, 10)], [], DiscountTypeDto.Percent, 6);
        Assert.Contains(tooMuch.Warnings, w => w.Code == "DiscountTooHigh" && w.Blocking);
        await Assert.ThrowsAsync<BusinessRuleException>(() => _t.ConfirmAsync(tooMuch));

        var withinLimit = await _t.DraftAsync(customer, [Line(product, 10)], [], DiscountTypeDto.Amount, 50); // 5 %
        Assert.DoesNotContain(withinLimit.Warnings, w => w.Blocking);

        var cheaper = await _t.DraftAsync(customer, [Line(product, 1, price: 80m)], []);
        Assert.Contains(cheaper.Warnings, w => w.Code == "NoChangePrice" && w.Blocking);

        // Without the bonus or discount permissions at all.
        _t.Permissions.Granted.Remove(Contracts.Security.Permissions.Sales.Bonus);
        _t.Permissions.Granted.Remove(Contracts.Security.Permissions.Sales.Discount);
        var noRights = await _t.DraftAsync(customer, [Line(product, 1, bonus: 1)], [], DiscountTypeDto.Amount, 1);
        Assert.Contains(noRights.Warnings, w => w.Code == "NoBonus");
        Assert.Contains(noRights.Warnings, w => w.Code == "NoDiscount");
    }

    [Fact]
    public async Task Selling_below_cost_warns_but_does_not_block()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, _) = await _t.StockedProductAsync(price: 100m, cost: 90m);

        // 2 sold + 1 bonus: revenue 200, cost 270.
        var draft = await _t.DraftAsync(customer, [Line(product, 2, bonus: 1)], [Cash(200)]);
        Assert.Contains(draft.Warnings, w => w.Code == "BelowCost" && !w.Blocking);
        await _t.ConfirmAsync(draft);
    }

    [Fact]
    public async Task Numbers_have_no_gaps_and_start_again_each_year()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, _) = await _t.StockedProductAsync(quantity: 10);

        var numbers = new List<string>();
        for (var i = 0; i < 3; i++)
            numbers.Add((await _t.ConfirmAsync(await _t.DraftAsync(customer, [Line(product, 1)], [Cash(100)]))).InvoiceNo);
        _t.Clock.UtcNow = new DateTime(2027, 1, 1, 6, 0, 0, DateTimeKind.Utc);
        numbers.Add((await _t.ConfirmAsync(await _t.DraftAsync(customer, [Line(product, 1)], [Cash(100)]))).InvoiceNo);

        Assert.Equal(["INV-2026-000001", "INV-2026-000002", "INV-2026-000003", "INV-2027-000001"], numbers);
    }

    [Fact]
    public async Task The_cash_customer_must_pay_everything_and_cannot_be_deleted_or_deactivated()
    {
        await _t.SeedAsync();
        var (product, _) = await _t.StockedProductAsync(price: 100m);

        var partly = await _t.DraftAsync(_t.CashCustomerId, [Line(product, 2)], [Cash(150)]);
        Assert.Contains(partly.Warnings, w => w.Code == "CashCustomerMustPay" && w.Blocking);
        await Assert.ThrowsAsync<BusinessRuleException>(() => _t.ConfirmAsync(partly));
        await _t.ConfirmAsync(await _t.DraftAsync(_t.CashCustomerId, [Line(product, 2)], [Cash(200)]));

        await Assert.ThrowsAsync<BusinessRuleException>(() => _t.Customers.DeleteAsync(_t.CashCustomerId, Ct));
        var cash = await _t.Customers.GetAsync(_t.CashCustomerId, Ct);
        await Assert.ThrowsAsync<BusinessRuleException>(() => _t.Customers.UpdateAsync(_t.CashCustomerId,
            new Contracts.Customers.SaveCustomerRequest(cash.Name, null, null, null, null, false, cash.Version), Ct));
    }

    [Fact]
    public async Task An_empty_invoice_has_only_input_warnings_which_the_desktop_holds_back_until_confirm()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, _) = await _t.StockedProductAsync(price: 100m, quantity: 2, cost: 150m);

        // Plan 12 §1: a new invoice only lacks input, so nothing is shown before Confirm.
        var empty = await _t.DraftAsync(null, []);
        Assert.Equal(["NoCustomer", "NoLines"], empty.Warnings.Select(w => w.Code).Order());
        Assert.All(empty.Warnings, w => Assert.True(DraftWarningCodes.IsInput(w.Code)));

        // Payment input warnings carry the payment's number, so the desktop can outline that row.
        var payments = await _t.DraftAsync(customer, [Line(product, 1)], [Cash(0), Transfer(100, _t.SdgAccountId, reference: " ")]);
        Assert.Contains(payments.Warnings, w => w.Code == "PaymentAmount" && w.Args![0] == "1");
        Assert.Contains(payments.Warnings, w => w.Code == "TransferReference" && w.Args![0] == "2");
        Assert.All(payments.Warnings.Where(w => DraftWarningCodes.PaymentInput.Contains(w.Code)), w => Assert.NotEmpty(w.Args!));

        // Business warnings are shown live, never held back.
        var shortage = await _t.DraftAsync(customer, [Line(product, 5)]);
        Assert.Contains(shortage.Warnings, w => w.Code == "NotEnoughStock");
        var belowCost = await _t.DraftAsync(customer, [Line(product, 2)]);
        Assert.Contains(belowCost.Warnings, w => w.Code == "BelowCost");
        Assert.DoesNotContain(shortage.Warnings.Concat(belowCost.Warnings), w => DraftWarningCodes.IsInput(w.Code));
    }

    [Fact]
    public async Task Cheques_are_recorded_pending_without_credit_and_a_cheque_number_is_used_once_per_bank()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, _) = await _t.StockedProductAsync(price: 100m);

        var invoice = await _t.ConfirmAsync(await _t.DraftAsync(customer, [Line(product, 5)], [_t.Cheque(500, "123456")]));

        var cheque = await _t.Db.IncomingCheques.SingleAsync(Ct);
        Assert.Equal((ChequeStatus.Pending, 500m, invoice.Id, _t.SdgAccountId), (cheque.Status, cheque.AmountSdg, cheque.SalesInvoiceId, cheque.DepositBankAccountId));
        Assert.Equal(ChequeStatusDto.Pending, Assert.Single(invoice.Payments).ChequeStatus);
        // The customer owes the amount until the cheque clears (plan 04); no cash / bank movement yet.
        Assert.Equal(500m, (await _t.Db.Customers.FindAsync([customer], Ct))!.BalanceSdg);
        Assert.Equal(CustomerEntryType.Invoice, Assert.Single(await _t.Db.CustomerLedgerEntries.Where(e => e.CustomerId == customer).ToListAsync(Ct)).EntryType);
        Assert.Equal(0, await _t.Db.TreasuryMovements.CountAsync(m => m.Type != TreasuryMovementType.OpeningBalance, Ct));

        var again = await _t.DraftAsync(customer, [Line(product, 1)], [_t.Cheque(100, "123456")]);
        var warning = Assert.Single(again.Warnings, w => w.Code == "ChequeExists");
        Assert.Contains(invoice.InvoiceNo, warning.Args!);
        var twice = await _t.DraftAsync(customer, [Line(product, 2)], [_t.Cheque(100, "777"), _t.Cheque(100, "777")]);
        Assert.Contains(twice.Warnings, w => w.Code == "ChequeTwice");
    }

    [Fact]
    public async Task Transfers_must_match_the_account_currency_and_extra_non_cash_money_is_refused()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, _) = await _t.StockedProductAsync(price: 100m);

        var wrong = await _t.DraftAsync(customer, [Line(product, 1)], [Transfer(100, _t.UsdAccountId, CurrencyDto.Sdg)]);
        Assert.Contains(wrong.Warnings, w => w.Code == "TransferCurrency" && w.Blocking);
        var noReference = await _t.DraftAsync(customer, [Line(product, 1)], [Transfer(100, _t.SdgAccountId, reference: " ")]);
        Assert.Contains(noReference.Warnings, w => w.Code == "TransferReference");
        var tooMuch = await _t.DraftAsync(customer, [Line(product, 1)], [Transfer(150, _t.SdgAccountId)]);
        Assert.Contains(tooMuch.Warnings, w => w.Code == "ExcessNonCash" && w.Blocking);

        // A USD transfer into the USD account is fine; the account moves in USD.
        await _t.ConfirmAsync(await _t.DraftAsync(customer, [Line(product, 5)], [Transfer(1, _t.UsdAccountId, CurrencyDto.Usd)]));
        Assert.Equal(1m, (await _t.Treasury.GetBankAccountsAsync(false, Ct)).Single(a => a.Id == _t.UsdAccountId).Balance);
    }

    [Fact]
    public async Task Todays_summary_counts_only_todays_invoices_split_into_cash_and_credit()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, _) = await _t.StockedProductAsync(price: 100m, quantity: 50);

        _t.Clock.UtcNow = _t.Clock.UtcNow.AddDays(-1);
        await _t.ConfirmAsync(await _t.DraftAsync(customer, [Line(product, 5)])); // yesterday: not counted
        _t.Clock.UtcNow = _t.Clock.UtcNow.AddDays(1);
        await _t.ConfirmAsync(await _t.DraftAsync(customer, [Line(product, 2)], [Cash(200)]));                 // cash 200
        await _t.ConfirmAsync(await _t.DraftAsync(customer, [Line(product, 1)], [Transfer(100, _t.SdgAccountId)])); // cash 100 (paid, any method)
        await _t.ConfirmAsync(await _t.DraftAsync(customer, [Line(product, 3)], [Cash(100)]));                 // credit 300 (200 left)
        await _t.ConfirmAsync(await _t.DraftAsync(customer, [Line(product, 4)]));                              // credit 400

        Assert.Equal(new SalesTodaySummaryDto(4, 2, 300m, 2, 700m), await _t.Sales.GetTodaySummaryAsync(Ct));

        // A cashier without view-all sees only their own invoices.
        _t.UseCashier();
        Assert.Equal(new SalesTodaySummaryDto(0, 0, 0m, 0, 0m), await _t.Sales.GetTodaySummaryAsync(Ct));
    }

    [Fact]
    public async Task Cached_balances_equal_the_sum_of_their_movements()
    {
        await _t.SeedAsync();
        var a = await _t.CustomerAsync("A");
        var b = await _t.CustomerAsync("B");
        var (product, _) = await _t.StockedProductAsync(price: 75m, quantity: 100);

        await _t.ConfirmAsync(await _t.DraftAsync(a, [Line(product, 3)], [Cash(100)]));
        await _t.ConfirmAsync(await _t.DraftAsync(b, [Line(product, 7)], [Cash(600), Transfer(100, _t.SdgAccountId, reference: "T2")]));
        await _t.ConfirmAsync(await _t.DraftAsync(a, [Line(product, 4)], [Cash(1, CurrencyDto.Usd)]));
        await _t.ConfirmAsync(await _t.DraftAsync(_t.CashCustomerId, [Line(product, 2)], [Cash(150)]));

        foreach (var c in await _t.Db.Customers.ToListAsync(Ct))
            Assert.Equal(c.BalanceSdg, await _t.Db.CustomerLedgerEntries.Where(e => e.CustomerId == c.Id).SumAsync(e => e.DebitSdg - e.CreditSdg, Ct));
        foreach (var box in await _t.Db.CashBoxes.ToListAsync(Ct))
            Assert.Equal(box.Balance, await _t.Db.TreasuryMovements
                .Where(m => m.AccountKind == TreasuryAccountKind.CashBox && m.AccountId == box.Id).SumAsync(m => m.Amount, Ct));
        // B: 700 paid on 525 → 175 change; 1 USD on 300 → the dollar into the USD box, 200 change out of the SDG box.
        Assert.Equal(100m + 425m - 200m + 150m, (await _t.Db.CashBoxes.SingleAsync(b => b.Id == CashBox.MainId, Ct)).Balance);
        Assert.Equal(1m, (await _t.Db.CashBoxes.SingleAsync(b => b.Id == CashBox.UsdId, Ct)).Balance);
        foreach (var account in await _t.Db.BankAccounts.ToListAsync(Ct))
            Assert.Equal(account.Balance, await _t.Db.TreasuryMovements
                .Where(m => m.AccountKind == TreasuryAccountKind.BankAccount && m.AccountId == account.Id).SumAsync(m => m.Amount, Ct));
        Assert.Equal(84, await StockAsync(product));
    }

    [Fact]
    public async Task Drafts_belong_to_their_cashier_and_invoices_are_seen_by_their_cashier_or_with_view_all()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, _) = await _t.StockedProductAsync();
        _t.UseCashier();
        var mine = await _t.DraftAsync(customer, [Line(product, 1)], [Cash(100)]);
        var invoice = await _t.ConfirmAsync(mine);
        var open = await _t.DraftAsync(customer, [Line(product, 1)]);

        _t.Use(3); // another cashier
        Assert.Empty(await _t.Sales.GetDraftsAsync(false, Ct));
        await Assert.ThrowsAsync<ForbiddenException>(() => _t.Sales.GetDraftAsync(open.Id, Ct));
        await Assert.ThrowsAsync<ForbiddenException>(() => _t.Sales.GetInvoiceAsync(invoice.Id, Ct));
        Assert.Empty((await _t.Sales.SearchInvoicesAsync(new SalesInvoiceQuery(), Ct)).Items);

        _t.Permissions.Granted.Add(Contracts.Security.Permissions.Sales.ViewAll);
        Assert.Equal(invoice.InvoiceNo, Assert.Single((await _t.Sales.SearchInvoicesAsync(new SalesInvoiceQuery { Search = "000001" }, Ct)).Items).InvoiceNo);
    }

    [Fact]
    public async Task The_first_print_is_the_original_later_prints_are_copies_and_need_the_reprint_permission()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, _) = await _t.StockedProductAsync();
        _t.UseCashier();
        var invoice = await _t.ConfirmAsync(await _t.DraftAsync(customer, [Line(product, 1)], [Cash(100)]));

        Assert.False((await _t.Sales.PrintAsync(invoice.Id, preview: true, Ct)).IsCopy);
        Assert.False((await _t.Sales.PrintAsync(invoice.Id, preview: false, Ct)).IsCopy);
        Assert.True((await _t.Sales.PrintAsync(invoice.Id, preview: true, Ct)).IsCopy); // the preview shows what comes next
        await Assert.ThrowsAsync<ForbiddenException>(() => _t.Sales.PrintAsync(invoice.Id, preview: false, Ct));

        _t.Permissions.Granted.Add(Contracts.Security.Permissions.Sales.Reprint);
        var copy = await _t.Sales.PrintAsync(invoice.Id, preview: false, Ct);
        Assert.True(copy.IsCopy);
        Assert.Equal(2, (await _t.Sales.GetInvoiceAsync(invoice.Id, Ct)).PrintCount);
    }

    [Fact]
    public async Task Sold_products_cannot_be_deleted()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, _) = await _t.StockedProductAsync();
        await _t.ConfirmAsync(await _t.DraftAsync(customer, [Line(product, 1)], [Cash(100)]));

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            _t.Inv.Purge.DeleteProductsAsync(new DeleteProductsRequest([product], DeleteConfirmation.English), Ct));
        Assert.Contains("sales invoices", ex.Message);
    }

    [Fact]
    public async Task A_bank_account_opening_balance_can_change_only_until_money_moves()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, _) = await _t.StockedProductAsync();
        var account = (await _t.Treasury.GetBankAccountsAsync(false, Ct)).Single(a => a.Id == _t.SdgAccountId);
        Assert.Equal((1000m, false), (account.Balance, account.HasMovements));

        account = await _t.Treasury.SaveBankAccountAsync(account.Id, new SaveBankAccountRequest(account.BankName, account.AccountHolder,
            account.AccountNumber, null, CurrencyDto.Sdg, 1200, true, null, account.Version), Ct);
        Assert.Equal(1200m, account.Balance);

        await _t.ConfirmAsync(await _t.DraftAsync(customer, [Line(product, 1)], [Transfer(100, account.Id)]));
        account = (await _t.Treasury.GetBankAccountsAsync(false, Ct)).Single(a => a.Id == _t.SdgAccountId);
        Assert.Equal((1300m, true), (account.Balance, account.HasMovements));
        await Assert.ThrowsAsync<BusinessRuleException>(() => _t.Treasury.SaveBankAccountAsync(account.Id, new SaveBankAccountRequest(
            account.BankName, account.AccountHolder, account.AccountNumber, null, CurrencyDto.Sdg, 0, true, null, account.Version), Ct));
        var movements = await _t.Treasury.GetBankAccountMovementsAsync(account.Id, new TreasuryMovementQuery(), Ct);
        Assert.Equal([TreasuryMovementTypeDto.SaleTransfer, TreasuryMovementTypeDto.OpeningBalance], movements.Items.Select(m => m.Type));
    }
}

public sealed class StockSignalTests
{
    private sealed class StockSignal : MedicalTrading.Application.Abstractions.INotificationSignal
    {
        public List<IReadOnlyCollection<long>> Sent { get; } = [];
        public void Changed() { }
        public void StockChanged(IReadOnlyCollection<long> productIds) => Sent.Add(productIds);
    }

    [Fact]
    public async Task Saving_stock_movements_tells_the_pos_screens_which_products_changed()
    {
        var ct = TestContext.Current.CancellationToken;
        var signal = new StockSignal();
        await using var db = new MedicalTrading.Infrastructure.Persistence.AppDbContext(
            new DbContextOptionsBuilder<MedicalTrading.Infrastructure.Persistence.AppDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            new Support.TestUser(), TimeProvider.System, signal);

        db.Banks.Add(new Bank { NameAr = "x" });
        await db.SaveChangesAsync(ct);
        Assert.Empty(signal.Sent); // nothing about stock

        db.StockMovements.AddRange(
            new StockMovement { ProductId = 7, BatchId = 1, Quantity = 50, DocumentType = "StockReceipt" },
            new StockMovement { ProductId = 7, BatchId = 2, Quantity = 5, DocumentType = "StockReceipt" },
            new StockMovement { ProductId = 9, BatchId = 3, Quantity = -1, DocumentType = "SalesInvoice" });
        await db.SaveChangesAsync(ct);

        Assert.Equal([7L, 9L], Assert.Single(signal.Sent).Order());
    }
}
