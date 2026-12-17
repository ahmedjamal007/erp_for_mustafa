using MedicalTrading.Application.Abstractions;
using MedicalTrading.Contracts.Treasury;
using MedicalTrading.Domain.Treasury;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Treasury;

/// <summary>The customers' cheques list, shared by Treasury and the cheque actions.</summary>
internal static class TreasuryCheques
{
    /// <summary>A class with init members (not a positional record), so EF can still filter on the projection.</summary>
    public sealed class Row
    {
        public required IncomingCheque c { get; init; }
        public required string BankName { get; init; }
        public required string Code { get; init; }
        public required string Name { get; init; }
        public string? InvoiceNo { get; init; }
        public string? PaymentNo { get; init; }
        public BankAccount? Account { get; init; }
    }

    public static IQueryable<Row> Rows(IApplicationDbContext db) =>
        from c in db.IncomingCheques.AsNoTracking()
        join b in db.Banks on c.BankId equals b.Id
        join cu in db.Customers on c.CustomerId equals cu.Id
        join i in db.SalesInvoices on c.SalesInvoiceId equals (long?)i.Id into invoices
        from i in invoices.DefaultIfEmpty()
        join p in db.CustomerPayments on c.CustomerPaymentId equals (long?)p.Id into payments
        from p in payments.DefaultIfEmpty()
        join a in db.BankAccounts on c.DepositBankAccountId equals (long?)a.Id into accounts
        from a in accounts.DefaultIfEmpty()
        select new Row
        {
            c = c, BankName = b.NameAr, Code = cu.Code, Name = cu.Name, InvoiceNo = i != null ? i.InvoiceNo : null,
            PaymentNo = p != null ? p.PaymentNo : null, Account = a,
        };

    public static async Task<List<IncomingChequeDto>> QueryAsync(IApplicationDbContext db, Func<IQueryable<Row>, IQueryable<Row>> filter, int skip,
        int take, CancellationToken cancellationToken)
    {
        var rows = await filter(Rows(db)).OrderByDescending(x => x.c.ReceivedAtUtc).ThenByDescending(x => x.c.Id).Skip(skip).Take(take)
            .ToListAsync(cancellationToken);
        return [.. rows.Select(x => new IncomingChequeDto(x.c.Id, x.c.BankId, x.BankName, x.c.ChequeNo, x.c.TransactionNo, (CurrencyDto)x.c.Currency,
            x.c.Amount, x.c.AmountSdg, x.c.AmountUsd, x.c.ChequeDate, x.c.CustomerId, x.Code, x.Name, x.c.SalesInvoiceId, x.InvoiceNo, x.Account?.Display,
            (ChequeStatusDto)x.c.Status, x.c.ReceivedAtUtc, x.c.Notes, x.c.DepositBankAccountId, x.c.CustomerPaymentId, x.PaymentNo, x.c.DecidedAtUtc,
            x.c.Version))];
    }
}
