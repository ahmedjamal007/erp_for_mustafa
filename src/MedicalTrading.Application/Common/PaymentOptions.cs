using MedicalTrading.Application.Abstractions;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Contracts.Suppliers;
using MedicalTrading.Contracts.Treasury;
using MedicalTrading.Domain.Treasury;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Common;

/// <summary>The choices of the payment rows (supplier payments, purchase invoices, customer debt payments).</summary>
internal static class PaymentOptions
{
    public static async Task<PaymentOptionsDto> LoadAsync(IApplicationDbContext db, RateBook rates, CancellationToken cancellationToken)
    {
        var accounts = await db.BankAccounts.AsNoTracking().Where(a => a.IsActive).OrderByDescending(a => a.Id).ToListAsync(cancellationToken);
        var banks = await db.Banks.AsNoTracking().Where(b => b.IsActive).OrderBy(b => b.NameAr)
            .Select(b => new PosBankDto(b.Id, b.NameAr)).ToListAsync(cancellationToken);
        var cash = await db.CashBoxes.AsNoTracking().ToDictionaryAsync(b => b.Id, b => b.Balance, cancellationToken);
        return new PaymentOptionsDto([.. accounts.Select(a => new PosBankAccountDto(a.Id, a.Display, (CurrencyDto)a.Currency))], banks,
            await rates.RateOnAsync(rates.Today, cancellationToken), cash.GetValueOrDefault(CashBox.MainId), cash.GetValueOrDefault(CashBox.UsdId));
    }
}
