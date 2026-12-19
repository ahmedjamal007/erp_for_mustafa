using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Domain.Customers;
using MedicalTrading.Domain.Inventory;
using MedicalTrading.Domain.Settings;
using MedicalTrading.Domain.Treasury;
using Microsoft.EntityFrameworkCore;
using static MedicalTrading.Tests.Sales.SalesTestContext;

namespace MedicalTrading.Tests.Sales;

/// <summary>Plan 14: sales returns (R24).</summary>
public sealed class SalesReturnTests : IDisposable
{
    private readonly SalesTestContext _t = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _t.Dispose();

    /// <summary>Returns these (line index, paid pieces, bonus pieces) of the invoice.</summary>
    private async Task<SalesReturnDto> ReturnAsync(string invoiceNo, string? reason, params (int Line, int Quantity, int Bonus)[] items)
    {
        var invoice = await _t.Returns.GetInvoiceForReturnAsync(invoiceNo, Ct);
        return await _t.Returns.CreateAsync(new CreateSalesReturnRequest(invoice.InvoiceId,
            [.. items.Select(i => new ReturnLineInput(invoice.Lines[i.Line].InvoiceLineId, i.Quantity, i.Bonus))], reason, Guid.NewGuid()), Ct);
    }

    private async Task<decimal> CashBoxAsync() => (await _t.Db.CashBoxes.AsNoTracking().FirstAsync(b => b.Id == CashBox.MainId, Ct)).Balance;
    private async Task<decimal> BalanceAsync(long customerId) => (await _t.Db.Customers.AsNoTracking().FirstAsync(c => c.Id == customerId, Ct)).BalanceSdg;
    private async Task<int> StockAsync(long batchId) => (await _t.Db.StockBatches.AsNoTracking().FirstAsync(b => b.Id == batchId, Ct)).QuantityOnHand;

    private async Task<decimal> LedgerSumAsync(long customerId) =>
        await _t.Db.CustomerLedgerEntries.Where(e => e.CustomerId == customerId).SumAsync(e => e.DebitSdg - e.CreditSdg, Ct);

    [Fact]
    public async Task A_return_puts_stock_back_lowers_the_debt_first_then_refunds_cash_and_never_changes_the_invoice()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, batch) = await _t.StockedProductAsync(price: 100m, quantity: 10);
        var invoice = await _t.ConfirmAsync(await _t.DraftAsync(customer, [Line(product, 5)], [Cash(200)])); // 500, 300 on credit
        Assert.Equal((5, 200m, 300m), (await StockAsync(batch), await CashBoxAsync(), await BalanceAsync(customer)));

        // 2 pieces = 200: all of it lowers the 300 still unpaid; no cash.
        var first = await ReturnAsync(invoice.InvoiceNo, "Damaged box", (0, 2, 0));
        Assert.Equal(("RET-2026-000001", 200m, 200m, 0m, "Damaged box"), (first.ReturnNo, first.ValueSdg, first.DebtReducedSdg, first.RefundSdg, first.Reason));
        Assert.Equal((7, 200m, 100m), (await StockAsync(batch), await CashBoxAsync(), await BalanceAsync(customer)));

        // 2 more = 200: 100 still unpaid is cleared, 100 comes back in cash.
        var second = await ReturnAsync(invoice.InvoiceNo, null, (0, 2, 0));
        Assert.Equal((200m, 100m, 100m), (second.ValueSdg, second.DebtReducedSdg, second.RefundSdg));
        Assert.Equal((9, 100m, 0m), (await StockAsync(batch), await CashBoxAsync(), await BalanceAsync(customer)));
        Assert.Equal(await BalanceAsync(customer), await LedgerSumAsync(customer));
        Assert.Equal(2, await _t.Db.StockMovements.CountAsync(m => m.Type == StockMovementType.SaleReturn, Ct));
        Assert.Equal(-100m, (await _t.Db.TreasuryMovements.SingleAsync(m => m.Type == TreasuryMovementType.SaleReturnRefund, Ct)).Amount);

        // The invoice itself is as it was confirmed; the screen shows what came back and what is left.
        var saved = await _t.Db.SalesInvoices.AsNoTracking().Include(i => i.Lines).FirstAsync(i => i.Id == invoice.Id, Ct);
        Assert.Equal((500m, 200m, 300m, 5), (saved.NetSdg, saved.PaidSdg, saved.RemainingSdg, saved.Lines.Single().Quantity));
        var again = await _t.Returns.GetInvoiceForReturnAsync(invoice.InvoiceNo, Ct);
        Assert.Equal((4, 1, 0m, 400m, 2), (again.Lines[0].ReturnedQuantity, again.Lines[0].ReturnableQuantity, again.OpenSdg, again.ReturnedSdg, again.Returns.Count));
    }

    [Fact]
    public async Task No_more_than_sold_minus_returned_and_bonus_pieces_come_back_apart_worth_nothing()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, batch) = await _t.StockedProductAsync(price: 100m, quantity: 10);
        var invoice = await _t.ConfirmAsync(await _t.DraftAsync(customer, [Line(product, 3, bonus: 1)]));

        await Assert.ThrowsAsync<BusinessRuleException>(() => ReturnAsync(invoice.InvoiceNo, null, (0, 4, 0)));
        await Assert.ThrowsAsync<BusinessRuleException>(() => ReturnAsync(invoice.InvoiceNo, null, (0, 0, 2)));
        await Assert.ThrowsAsync<ValidationException>(() => ReturnAsync(invoice.InvoiceNo, null, (0, 0, 0)));

        var bonusOnly = await ReturnAsync(invoice.InvoiceNo, null, (0, 0, 1));
        Assert.Equal(0m, bonusOnly.ValueSdg);
        var rest = await ReturnAsync(invoice.InvoiceNo, null, (0, 3, 0));
        Assert.Equal(300m, rest.ValueSdg);
        Assert.Equal(10, await StockAsync(batch));
        await Assert.ThrowsAsync<BusinessRuleException>(() => ReturnAsync(invoice.InvoiceNo, null, (0, 1, 0)));
        Assert.Equal(0m, await BalanceAsync(customer));
    }

    [Fact]
    public async Task The_value_takes_off_the_discount_share_uses_the_invoice_rate_and_all_returns_add_up_to_the_net()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, _) = await _t.StockedProductAsync(price: 100m, quantity: 10);
        // 300 − 10 discount = 290, fully paid in cash.
        var invoice = await _t.ConfirmAsync(await _t.DraftAsync(customer, [Line(product, 3)], [Cash(290)], DiscountTypeDto.Amount, 10));

        // Today's rate changes after the sale: the return still uses the invoice's 500.
        _t.Db.ExchangeRates.Add(new ExchangeRate { SdgPerUsd = 600m, EffectiveFromUtc = _t.Clock.UtcNow });
        await _t.Db.SaveChangesAsync(Ct);
        _t.Clock.UtcNow = _t.Clock.UtcNow.AddHours(1);

        var one = await ReturnAsync(invoice.InvoiceNo, null, (0, 1, 0));
        Assert.Equal((96.67m, 0.19m, Rate, 0m, 96.67m), (one.ValueSdg, one.ValueUsd, one.ExchangeRate, one.DebtReducedSdg, one.RefundSdg));
        var rest = await ReturnAsync(invoice.InvoiceNo, null, (0, 2, 0)); // empties the invoice: what is left of the net
        Assert.Equal(193.33m, rest.ValueSdg);
        Assert.Equal(290m, one.ValueSdg + rest.ValueSdg);
        Assert.Equal((0m, 0m), (await CashBoxAsync(), await BalanceAsync(customer)));
    }

    [Fact]
    public async Task A_refund_bigger_than_the_cash_box_is_refused_and_nothing_changes()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, batch) = await _t.StockedProductAsync(price: 100m, quantity: 10);
        var invoice = await _t.ConfirmAsync(await _t.DraftAsync(customer, [Line(product, 2)], [Transfer(200, _t.SdgAccountId)])); // no cash in the box

        var error = await Assert.ThrowsAsync<BusinessRuleException>(() => ReturnAsync(invoice.InvoiceNo, null, (0, 1, 0)));
        Assert.Contains("cash box", error.Message, StringComparison.Ordinal);
        Assert.Equal((8, 0), (await StockAsync(batch), await _t.Db.SalesReturns.CountAsync(Ct)));
    }

    [Fact]
    public async Task The_walk_in_customer_gets_everything_back_in_cash_and_a_repeated_request_saves_once()
    {
        await _t.SeedAsync();
        var (product, _) = await _t.StockedProductAsync(price: 100m, quantity: 10);
        var invoice = await _t.ConfirmAsync(await _t.DraftAsync(_t.CashCustomerId, [Line(product, 2)], [Cash(200)]));
        var open = await _t.Returns.GetInvoiceForReturnAsync(invoice.InvoiceNo, Ct);
        Assert.True(open.IsCashCustomer);

        var request = new CreateSalesReturnRequest(open.InvoiceId, [new ReturnLineInput(open.Lines[0].InvoiceLineId, 2, 0)], null, Guid.NewGuid());
        var first = await _t.Returns.CreateAsync(request, Ct);
        var repeated = await _t.Returns.CreateAsync(request, Ct);
        Assert.Equal(first.Id, repeated.Id);
        Assert.Equal((200m, 0m, 200m), (first.ValueSdg, first.DebtReducedSdg, first.RefundSdg));
        Assert.Equal((1, 0m, 0m), (await _t.Db.SalesReturns.CountAsync(Ct), await CashBoxAsync(), await BalanceAsync(_t.CashCustomerId)));
    }

    [Fact]
    public async Task A_refund_does_not_become_a_debt_and_other_unpaid_invoices_stay_as_they_were()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, _) = await _t.StockedProductAsync(price: 100m, quantity: 20);
        await _t.ConfirmAsync(await _t.DraftAsync(customer, [Line(product, 5)]));                       // older: 500 unpaid (1 USD)
        _t.Clock.UtcNow = _t.Clock.UtcNow.AddMinutes(5);
        var paid = await _t.ConfirmAsync(await _t.DraftAsync(customer, [Line(product, 3)], [Cash(300)])); // fully paid

        var back = await ReturnAsync(paid.InvoiceNo, null, (0, 1, 0));
        Assert.Equal((0m, 100m), (back.DebtReducedSdg, back.RefundSdg));

        var card = await _t.Customers.GetAsync(customer, Ct);
        Assert.Equal((500m, 1m), (card.BalanceSdg, card.BalanceUsd));
        Assert.Equal(500m, await LedgerSumAsync(customer));
        Assert.Equal(2, await _t.Db.CustomerLedgerEntries.CountAsync(e => e.EntryType == CustomerEntryType.Return || e.EntryType == CustomerEntryType.Refund, Ct));
    }

    [Fact]
    public async Task A_return_lowers_the_usd_debt_at_the_invoice_rate()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, _) = await _t.StockedProductAsync(price: 100m, quantity: 10);
        await _t.ConfirmAsync(await _t.DraftAsync(customer, [Line(product, 5)])); // 500 SDG = 1 USD at 500

        await ReturnAsync("1", null, (0, 2, 0)); // only the digits: this year's INV-2026-000001
        var card = await _t.Customers.GetAsync(customer, Ct);
        Assert.Equal((300m, 0.6m), (card.BalanceSdg, card.BalanceUsd));
    }

    [Fact]
    public async Task Todays_summary_shows_the_returns_of_the_day()
    {
        await _t.SeedAsync();
        var customer = await _t.CustomerAsync();
        var (product, _) = await _t.StockedProductAsync(price: 100m, quantity: 10);
        var invoice = await _t.ConfirmAsync(await _t.DraftAsync(customer, [Line(product, 5)]));
        await ReturnAsync(invoice.InvoiceNo, null, (0, 1, 0));
        await ReturnAsync(invoice.InvoiceNo, null, (0, 2, 0));

        var today = await _t.Sales.GetTodaySummaryAsync(Ct);
        Assert.Equal((1, 2, 300m), (today.Count, today.ReturnCount, today.ReturnSdg));
        var list = await _t.Returns.SearchAsync(new SalesReturnQuery { From = new DateOnly(2026, 12, 15) }, Ct);
        Assert.Equal(2, list.TotalCount);
        Assert.Equal("RET-2026-000002", list.Items[0].ReturnNo);
    }
}
