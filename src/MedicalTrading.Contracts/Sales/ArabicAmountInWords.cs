using System.Text;

namespace MedicalTrading.Contracts.Sales;

/// <summary>
/// The amount in Arabic words printed on invoices (plan 10 §4, P9): «فقط مائة ألف وخمسمائة جنيه سوداني وخمسة وعشرون قرش لا غير».
/// Piastres are written only when there are any. Shared by the server and the desktop.
/// </summary>
public static class ArabicAmountInWords
{
    private static readonly string[] Ones =
        ["", "واحد", "اثنان", "ثلاثة", "أربعة", "خمسة", "ستة", "سبعة", "ثمانية", "تسعة", "عشرة",
         "أحد عشر", "اثنا عشر", "ثلاثة عشر", "أربعة عشر", "خمسة عشر", "ستة عشر", "سبعة عشر", "ثمانية عشر", "تسعة عشر"];

    private static readonly string[] Tens = ["", "", "عشرون", "ثلاثون", "أربعون", "خمسون", "ستون", "سبعون", "ثمانون", "تسعون"];

    private static readonly string[] Hundreds =
        ["", "مائة", "مائتان", "ثلاثمائة", "أربعمائة", "خمسمائة", "ستمائة", "سبعمائة", "ثمانمائة", "تسعمائة"];

    /// <summary>Scale words: one, two, plural (3–10), singular accusative (11–99).</summary>
    private static readonly (string One, string Two, string Plural, string Accusative)[] Scales =
    [
        ("", "", "", ""),
        ("ألف", "ألفان", "آلاف", "ألفاً"),
        ("مليون", "مليونان", "ملايين", "مليوناً"),
        ("مليار", "ملياران", "مليارات", "ملياراً"),
    ];

    public static string Sdg(decimal amount)
    {
        amount = Math.Round(Math.Abs(amount), 2, MidpointRounding.AwayFromZero);
        var pounds = (long)decimal.Truncate(amount);
        var piastres = (int)((amount - pounds) * 100);
        var text = new StringBuilder("فقط ");
        if (pounds > 0 || piastres == 0)
            text.Append(Number(pounds)).Append(" جنيه سوداني");
        if (piastres > 0)
        {
            if (pounds > 0) text.Append(" و");
            text.Append(Number(piastres)).Append(" قرش");
        }
        return text.Append(" لا غير").ToString();
    }

    /// <summary>A whole number in words (0 = «صفر»), up to 999 billion.</summary>
    public static string Number(long value)
    {
        if (value == 0) return "صفر";
        if (value < 0 || value >= 1_000_000_000_000) throw new ArgumentOutOfRangeException(nameof(value));
        var parts = new List<string>();
        for (var scale = 3; scale >= 0; scale--)
        {
            var unit = (long)Math.Pow(1000, scale);
            var group = (int)(value / unit % 1000);
            if (group == 0) continue;
            parts.Add(scale == 0 ? BelowThousand(group) : WithScale(group, Scales[scale]));
        }
        return string.Join(" و", parts);
    }

    private static string WithScale(int group, (string One, string Two, string Plural, string Accusative) words)
    {
        if (group == 1) return words.One;
        if (group == 2) return words.Two;
        var lastTwo = group % 100;
        var noun = lastTwo is >= 3 and <= 10 ? words.Plural : lastTwo is >= 11 and <= 99 ? words.Accusative : words.One;
        return BelowThousand(group) + " " + noun;
    }

    private static string BelowThousand(int n)
    {
        var parts = new List<string>();
        if (n >= 100) parts.Add(Hundreds[n / 100]);
        var rest = n % 100;
        if (rest > 0)
        {
            if (rest < 20) parts.Add(Ones[rest]);
            else
            {
                var unit = rest % 10;
                parts.Add(unit == 0 ? Tens[rest / 10] : Ones[unit] + " و" + Tens[rest / 10]);
            }
        }
        return string.Join(" و", parts);
    }
}
