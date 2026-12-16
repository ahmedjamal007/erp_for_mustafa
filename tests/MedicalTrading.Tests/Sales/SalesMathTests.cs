using MedicalTrading.Contracts.Sales;
using MedicalTrading.Contracts.Treasury;

namespace MedicalTrading.Tests.Sales;

public sealed class SalesMathTests
{
    [Fact]
    public void Totals_round_to_two_decimals_with_percent_discount_and_usd()
    {
        var t = SalesMath.Compute([(3, 33.335m), (1, 10m)], DiscountTypeDto.Percent, 7.5m, [], 500m);

        Assert.Equal(110.01m, t.SubtotalSdg);       // 3 × 33.335 = 100.005 → 100.01 (half away from zero)
        Assert.Equal(8.25m, t.DiscountSdg);         // 110.01 × 7.5 % = 8.25075
        Assert.Equal(101.76m, t.NetSdg);
        Assert.Equal(0.20m, t.NetUsd);              // 101.76 / 500 = 0.20352
        Assert.Equal(101.76m, t.RemainingSdg);
    }

    [Fact]
    public void Amount_discount_never_exceeds_the_subtotal()
    {
        var t = SalesMath.Compute([(1, 100m)], DiscountTypeDto.Amount, 250m, [], 500m);
        Assert.Equal((100m, 0m), (t.DiscountSdg, t.NetSdg));
    }

    [Fact]
    public void Cash_above_the_total_is_change_and_usd_cash_is_converted_at_the_rate()
    {
        // Net 1,200: 2 USD (= 1,000 SDG) + 500 SDG cash = 1,500 → change 300.
        var t = SalesMath.Compute([(12, 100m)], DiscountTypeDto.None, 0,
            [(PaymentMethodDto.Cash, CurrencyDto.Usd, 2m), (PaymentMethodDto.Cash, CurrencyDto.Sdg, 500m)], 500m);

        Assert.Equal((1500m, 300m, 1200m, 0m, 0m), (t.PaidSdg, t.ChangeSdg, t.CountedPaidSdg, t.RemainingSdg, t.ExcessNonCashSdg));
    }

    [Fact]
    public void Change_comes_only_from_cash_and_the_rest_of_an_overpayment_is_excess()
    {
        // Net 1,000: transfer 900 + cash 300 → over 200, all of it change (cash 300 ≥ 200).
        var a = SalesMath.Compute([(10, 100m)], DiscountTypeDto.None, 0,
            [(PaymentMethodDto.BankTransfer, CurrencyDto.Sdg, 900m), (PaymentMethodDto.Cash, CurrencyDto.Sdg, 300m)], 500m);
        Assert.Equal((200m, 0m), (a.ChangeSdg, a.ExcessNonCashSdg));

        // Net 1,000: transfer 1,100 + cash 50 → over 150, change 50, 100 is non-cash excess (refused at confirmation).
        var b = SalesMath.Compute([(10, 100m)], DiscountTypeDto.None, 0,
            [(PaymentMethodDto.BankTransfer, CurrencyDto.Sdg, 1100m), (PaymentMethodDto.Cash, CurrencyDto.Sdg, 50m)], 500m);
        Assert.Equal((50m, 100m, 0m), (b.ChangeSdg, b.ExcessNonCashSdg, b.RemainingSdg));
    }

    [Fact]
    public void Partial_payment_leaves_the_rest_on_the_customer()
    {
        var t = SalesMath.Compute([(10, 100m)], DiscountTypeDto.None, 0, [(PaymentMethodDto.Cash, CurrencyDto.Sdg, 400m)], 500m);
        Assert.Equal((600m, 1.2m, 0m), (t.RemainingSdg, t.RemainingUsd, t.ChangeSdg));
    }

    [Theory]
    [InlineData(0, "صفر")]
    [InlineData(1, "واحد")]
    [InlineData(11, "أحد عشر")]
    [InlineData(21, "واحد وعشرون")]
    [InlineData(121, "مائة وواحد وعشرون")]
    [InlineData(200, "مائتان")]
    [InlineData(1000, "ألف")]
    [InlineData(2000, "ألفان")]
    [InlineData(3000, "ثلاثة آلاف")]
    [InlineData(11000, "أحد عشر ألفاً")]
    [InlineData(100000, "مائة ألف")]
    [InlineData(2_500_000, "مليونان وخمسمائة ألف")]
    [InlineData(15_000_000, "خمسة عشر مليوناً")]
    [InlineData(1_000_000_001, "مليار وواحد")]
    public void Numbers_in_arabic_words(long value, string expected) => Assert.Equal(expected, ArabicAmountInWords.Number(value));

    [Theory]
    [InlineData("1500", "فقط ألف وخمسمائة جنيه سوداني لا غير")]
    [InlineData("100500.25", "فقط مائة ألف وخمسمائة جنيه سوداني وخمسة وعشرون قرش لا غير")]
    [InlineData("0.5", "فقط خمسون قرش لا غير")]
    [InlineData("0", "فقط صفر جنيه سوداني لا غير")]
    public void Amounts_in_arabic_words(string amount, string expected) =>
        Assert.Equal(expected, ArabicAmountInWords.Sdg(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));
}
