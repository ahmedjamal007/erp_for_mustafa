using MedicalTrading.Contracts.Treasury;

namespace MedicalTrading.Contracts.Sales;

/// <param name="PaidSdg">All payments in SDG (cash, transfers and cheques), before the change.</param>
/// <param name="CountedPaidSdg">What counts toward the invoice: paid − change, at most the net.</param>
/// <param name="ChangeSdg">Cash to give back (plan 10 P2): only from cash.</param>
/// <param name="ExcessNonCashSdg">Overpayment that cannot be given back (cheque / transfer above the total): confirmation is refused (S2).</param>
public record SalesTotals(
    decimal SubtotalSdg, decimal DiscountSdg, decimal NetSdg, decimal NetUsd, decimal PaidSdg, decimal CashSdg, decimal ChangeSdg,
    decimal CountedPaidSdg, decimal RemainingSdg, decimal RemainingUsd, decimal ExcessNonCashSdg, decimal DiscountPercent);

/// <summary>
/// The invoice arithmetic (plan 10 §4), shared by the server (which decides) and the desktop (which shows it while typing), so both
/// always agree. SDG and USD are rounded to 2 decimals, half away from zero.
/// </summary>
public static class SalesMath
{
    public const int Decimals = 2;

    public static decimal Round(decimal value) => decimal.Round(value, Decimals, MidpointRounding.AwayFromZero);

    public static decimal LineTotal(int quantity, decimal unitPrice) => Round(quantity * unitPrice);

    public static decimal Discount(decimal subtotal, DiscountTypeDto type, decimal value) => type switch
    {
        DiscountTypeDto.Amount => Round(Math.Clamp(value, 0, subtotal)),
        DiscountTypeDto.Percent => Round(subtotal * Math.Clamp(value, 0, 100) / 100m),
        _ => 0,
    };

    public static decimal ToSdg(CurrencyDto currency, decimal amount, decimal? rate) =>
        currency == CurrencyDto.Usd ? (rate is > 0 ? Round(amount * rate.Value) : 0) : Round(amount);

    public static decimal ToUsd(decimal sdg, decimal? rate) => rate is > 0 ? Round(sdg / rate.Value) : 0;

    public static SalesTotals Compute(IEnumerable<(int Quantity, decimal UnitPrice)> lines, DiscountTypeDto discountType, decimal discountValue,
        IEnumerable<(PaymentMethodDto Method, CurrencyDto Currency, decimal Amount)> payments, decimal? rate)
    {
        var subtotal = lines.Sum(l => LineTotal(l.Quantity, l.UnitPrice));
        var discount = Discount(subtotal, discountType, discountValue);
        var net = subtotal - discount;
        decimal paid = 0, cash = 0;
        foreach (var p in payments)
        {
            var sdg = ToSdg(p.Currency, p.Amount, rate);
            paid += sdg;
            if (p.Method == PaymentMethodDto.Cash) cash += sdg;
        }
        var over = Math.Max(0, paid - net);
        var change = Math.Min(over, cash);
        var counted = Math.Min(paid - change, net);
        var remaining = Math.Max(0, net - counted);
        var percent = subtotal > 0 ? Math.Round(discount * 100m / subtotal, 4) : 0;
        return new SalesTotals(subtotal, discount, net, ToUsd(net, rate), paid, cash, change, counted, remaining, ToUsd(remaining, rate),
            over - change, percent);
    }
}
