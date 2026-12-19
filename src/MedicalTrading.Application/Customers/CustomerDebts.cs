using MedicalTrading.Application.Abstractions;
using MedicalTrading.Domain.Customers;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Customers;

/// <summary>A debt (an invoice) with what is still unpaid, in SDG and in USD at the debt's own rate.</summary>
public sealed record OpenDebt(long SourceId, string DocumentNumber, DateTime DateUtc, decimal AmountSdg, decimal AmountUsd, decimal OpenSdg, decimal OpenUsd);

/// <summary>
/// Which debts of a customer are still unpaid (plan 12 §3, client answer Q4, 2026-12-19). The debt is kept in SDG. Each sale also
/// fixes its USD value at the rate of that day, and that USD value never changes with later rates.
/// <list type="bullet">
/// <item>Money paid on the invoice itself (at the sale, or a cheque given with it and cleared later) settles that invoice.</item>
/// <item>Any other money (debt payments, their cheques) settles the oldest debts first.</item>
/// <item>A sales return (plan 14) settles its own invoice; the part paid back in cash (a <c>Refund</c> debit of the same return) is not a
/// debt, it only takes that part off the return's credit.</item>
/// <item>The unpaid USD of a debt = its USD value × unpaid SDG ÷ its SDG amount (300,000 SDG at 3,000 = 100 USD; half paid = 50 USD).</item>
/// </list>
/// The customer's USD balance is the sum over the open debts; today's rate is never used.
/// </summary>
public static class CustomerDebts
{
    /// <summary>One ledger row as the calculation needs it. <paramref name="InvoiceId"/> is the invoice a credit belongs to, if any.</summary>
    public sealed record Row(long Id, DateTime DateUtc, CustomerEntryType Type, long SourceId, string DocumentNumber,
        decimal DebitSdg, decimal CreditSdg, decimal UsdAmount, long? InvoiceId);

    /// <summary>The open debts, oldest first.</summary>
    public static List<OpenDebt> Settle(IEnumerable<Row> rows)
    {
        var ordered = rows.OrderBy(r => r.DateUtc).ThenBy(r => r.Id).ToList();
        var refunds = ordered.Where(r => r.Type == CustomerEntryType.Refund).GroupBy(r => r.SourceId).ToDictionary(g => g.Key, g => g.Sum(r => r.DebitSdg));
        var debts = ordered.Where(r => r.DebitSdg > 0 && r.Type != CustomerEntryType.Refund).Select(r => new Debt(r)).ToList();
        var byInvoice = debts.Where(d => d.Row.Type == CustomerEntryType.Invoice).GroupBy(d => d.Row.SourceId).ToDictionary(g => g.Key, g => g.First());

        var general = 0m;
        foreach (var credit in ordered.Where(r => r.CreditSdg > 0))
        {
            var left = credit.CreditSdg;
            if (credit.Type == CustomerEntryType.Return && refunds.TryGetValue(credit.SourceId, out var refunded))
                left = Math.Max(0, left - refunded);
            if (credit.InvoiceId is { } invoiceId && byInvoice.TryGetValue(invoiceId, out var own))
            {
                var used = Math.Min(own.Open, left);
                own.Open -= used;
                left -= used;
            }
            general += left;
        }
        foreach (var debt in debts)
        {
            if (general <= 0) break;
            var used = Math.Min(debt.Open, general);
            debt.Open -= used;
            general -= used;
        }

        return [.. debts.Where(d => d.Open > 0).Select(d => new OpenDebt(d.Row.SourceId, d.Row.DocumentNumber, d.Row.DateUtc, d.Row.DebitSdg,
            d.Row.UsdAmount, d.Open, d.Row.UsdAmount * d.Open / d.Row.DebitSdg))];
    }

    /// <summary>Total unpaid USD of these debts, to the cent.</summary>
    public static decimal Usd(IEnumerable<OpenDebt> debts) => decimal.Round(debts.Sum(d => d.OpenUsd), 2);

    /// <summary>
    /// The open debts of each customer (only customers that have ledger rows appear), counting the entries before
    /// <paramref name="beforeUtc"/> when it is given (a statement that ends in the past).
    /// </summary>
    public static async Task<Dictionary<long, List<OpenDebt>>> LoadAsync(IApplicationDbContext db, IReadOnlyCollection<long> customerIds,
        DateTime? beforeUtc, CancellationToken cancellationToken)
    {
        var result = new Dictionary<long, List<OpenDebt>>();
        foreach (var chunk in customerIds.Distinct().Chunk(500))
        {
            var entries = db.CustomerLedgerEntries.AsNoTracking().Where(e => chunk.Contains(e.CustomerId));
            if (beforeUtc is { } before) entries = entries.Where(e => e.EntryDateUtc < before);
            var rows = await (from e in entries
                              // A cleared cheque's source is the cheque (at most one match by id); it belongs to the invoice it came with.
                              join c in db.IncomingCheques.AsNoTracking() on e.SourceId equals c.Id into cheques
                              from c in cheques.DefaultIfEmpty()
                              // A return's source is the return; it belongs to the invoice it came from (plan 14).
                              join r in db.SalesReturns.AsNoTracking() on e.SourceId equals r.Id into returns
                              from r in returns.DefaultIfEmpty()
                              select new
                              {
                                  e.CustomerId, e.Id, e.EntryDateUtc, e.EntryType, e.SourceId, e.DocumentNumber, e.DebitSdg, e.CreditSdg, e.UsdAmount,
                                  ChequeInvoiceId = c == null ? null : c.SalesInvoiceId,
                                  ReturnInvoiceId = r == null ? (long?)null : r.SalesInvoiceId,
                              }).ToListAsync(cancellationToken);
            foreach (var customer in rows.GroupBy(r => r.CustomerId))
                result[customer.Key] = Settle(customer.Select(e => new Row(e.Id, e.EntryDateUtc, e.EntryType, e.SourceId, e.DocumentNumber,
                    e.DebitSdg, e.CreditSdg, e.UsdAmount,
                    e.EntryType switch
                    {
                        CustomerEntryType.InvoicePayment => e.SourceId,
                        CustomerEntryType.ChequeCleared => e.ChequeInvoiceId,
                        CustomerEntryType.Return => e.ReturnInvoiceId,
                        _ => null,
                    })));
        }
        return result;
    }

    private sealed class Debt(Row row)
    {
        public Row Row { get; } = row;
        public decimal Open { get; set; } = row.DebitSdg;
    }
}
