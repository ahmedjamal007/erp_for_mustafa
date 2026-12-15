using System.Globalization;
using System.Text;

namespace MedicalTrading.Desktop.Core;

/// <summary>
/// Number display and input. Display always uses Western digits and "," grouping (see LocalizationService);
/// input also accepts Arabic-Indic digits and Arabic separators typed on an Arabic keyboard.
/// </summary>
public static class Numbers
{
    /// <summary>An exchange rate: grouping, up to 4 decimals, no trailing zeros (5,000 / 5,012.5).</summary>
    public static string Rate(decimal value) => value.ToString("#,##0.####", CultureInfo.InvariantCulture);

    /// <summary>An amount of money: grouping, up to 2 decimals (150 / 1,250.5).</summary>
    public static string Money(decimal value) => value.ToString("#,##0.##", CultureInfo.InvariantCulture);

    public static bool TryParseDecimal(string? text, out decimal value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var normalized = new StringBuilder(text.Length);
        foreach (var c in text.Trim())
        {
            normalized.Append(c switch
            {
                >= '٠' and <= '٩' => (char)('0' + (c - '٠')), // Arabic-Indic digits
                >= '۰' and <= '۹' => (char)('0' + (c - '۰')), // Extended (Persian) digits
                '٫' => '.', // Arabic decimal separator
                '٬' or '،' => ',', // Arabic thousands separator / Arabic comma
                _ => c,
            });
        }
        return decimal.TryParse(normalized.ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }
}
