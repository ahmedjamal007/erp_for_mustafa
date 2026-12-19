using MedicalTrading.Contracts.Common;

namespace MedicalTrading.Contracts.Sales;

/// <summary>One invoice line as the return screen shows it: what was sold, what already came back, what can still come back.</summary>
public record ReturnInvoiceLineDto(long InvoiceLineId, int LineNo, string ProductCode, string ProductNameAr, string BatchNo, DateOnly? ExpiryDate,
    int Quantity, int BonusQuantity, int ReturnedQuantity, int ReturnedBonus, decimal UnitPriceSdg, decimal LineTotalSdg)
{
    public int ReturnableQuantity => Quantity - ReturnedQuantity;
    public int ReturnableBonus => BonusQuantity - ReturnedBonus;
}

/// <summary>
/// A confirmed invoice opened for a return (plan 14): its lines with what can still come back, what is unpaid on it today
/// (<paramref name="OpenSdg"/>, after later payments and earlier returns) and the value of earlier returns.
/// </summary>
public record ReturnInvoiceDto(long InvoiceId, string InvoiceNo, DateTime ConfirmedAtUtc, string CustomerCode, string CustomerName,
    bool IsCashCustomer, string? CashierName, decimal ExchangeRate, decimal SubtotalSdg, decimal DiscountSdg, decimal NetSdg, decimal PaidSdg,
    decimal OpenSdg, decimal ReturnedSdg, IReadOnlyList<ReturnInvoiceLineDto> Lines, IReadOnlyList<SalesReturnListItemDto> Returns);

/// <param name="Quantity">Paid pieces coming back.</param>
/// <param name="BonusQuantity">Bonus pieces coming back (worth 0).</param>
public record ReturnLineInput(long InvoiceLineId, int Quantity, int BonusQuantity);

/// <param name="RequestId">New for each attempt from the screen: a repeated request returns the first return.</param>
public record CreateSalesReturnRequest(long SalesInvoiceId, IReadOnlyList<ReturnLineInput> Lines, string? Reason, Guid RequestId);

public record SalesReturnLineDto(int LineNo, string ProductCode, string ProductNameAr, string BatchNo, DateOnly? ExpiryDate, int Quantity,
    int BonusQuantity, decimal UnitPriceSdg, decimal ValueSdg);

/// <param name="DebtReducedSdg">How much of the value lowered what was unpaid on the invoice.</param>
/// <param name="RefundSdg">The rest, paid back in cash from the SDG cash box.</param>
public record SalesReturnDto(long Id, string ReturnNo, DateTime ReturnedAtUtc, long InvoiceId, string InvoiceNo, DateTime InvoiceDateUtc,
    string CustomerCode, string CustomerName, string? UserName, string? Reason, decimal ExchangeRate, decimal ValueSdg, decimal ValueUsd,
    decimal DebtReducedSdg, decimal RefundSdg, int PrintCount, IReadOnlyList<SalesReturnLineDto> Lines);

public record SalesReturnListItemDto(long Id, string ReturnNo, DateTime ReturnedAtUtc, long InvoiceId, string InvoiceNo, string CustomerName,
    string? UserName, decimal ValueSdg, decimal DebtReducedSdg, decimal RefundSdg);

/// <summary>Search: return no., invoice no., customer name / code. Dates are inclusive local days.</summary>
public record SalesReturnQuery : PagedRequest
{
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
}

/// <param name="IsCopy">Printed before: marked "نسخة".</param>
public record ReturnPrintDto(SalesReturnDto Return, PrintHeaderDto Header, bool IsCopy);

/// <summary>
/// The value of a return (plan 14 §1.2), shared by the screen (live summary) and the server so both say the same.
/// A piece is worth its line price less its share of the invoice discount; bonus pieces are worth 0. The return that empties the
/// invoice takes what is left of the net, so all returns together never pass the invoice's net.
/// </summary>
public static class ReturnMath
{
    /// <summary>The value of <paramref name="quantity"/> paid pieces of a line at <paramref name="unitPrice"/>.</summary>
    public static decimal LineValue(int quantity, decimal unitPrice, decimal subtotalSdg, decimal netSdg) =>
        quantity <= 0 || subtotalSdg <= 0 ? 0 : SalesMath.Round(quantity * unitPrice * netSdg / subtotalSdg);

    /// <param name="lineValues">The value of each line of this return.</param>
    /// <param name="emptiesInvoice">After this return nothing (paid or bonus) is left to return.</param>
    /// <param name="returnedBeforeSdg">The value of the invoice's earlier returns.</param>
    public static decimal Total(IEnumerable<decimal> lineValues, bool emptiesInvoice, decimal netSdg, decimal returnedBeforeSdg)
    {
        var left = Math.Max(0, netSdg - returnedBeforeSdg);
        return emptiesInvoice ? left : Math.Min(left, lineValues.Sum());
    }

    /// <summary>The value first lowers what is unpaid on the invoice; the rest is refunded in cash.</summary>
    public static (decimal DebtReduced, decimal Refund) Split(decimal valueSdg, decimal openSdg)
    {
        var debt = Math.Min(Math.Max(openSdg, 0), valueSdg);
        return (debt, valueSdg - debt);
    }
}
