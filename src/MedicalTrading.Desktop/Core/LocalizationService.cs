using System.Windows;

namespace MedicalTrading.Desktop.Core;

public sealed record LanguageOption(string Code, string DisplayName);

/// <summary>
/// Switches UI text between English and Arabic by swapping the Strings.xx.xaml dictionary.
/// Views use {DynamicResource Key}, so text and right-to-left layout update instantly.
/// Number and date formats are deliberately left unchanged (Western digits, Gregorian calendar).
/// </summary>
public sealed class LocalizationService
{
    public static IReadOnlyList<LanguageOption> Languages { get; } =
    [
        new("ar", "العربية"),
        new("en", "English"),
    ];

    public string CurrentLanguage { get; private set; } = "en";

    public bool IsRightToLeft => CurrentLanguage == "ar";

    public string this[string key] =>
        System.Windows.Application.Current?.TryFindResource(key) as string ?? key;

    public void Apply(string? languageCode)
    {
        var code = Languages.Any(l => l.Code == languageCode) ? languageCode! : "en";
        var dictionaries = System.Windows.Application.Current.Resources.MergedDictionaries;
        var current = dictionaries.FirstOrDefault(d => d.Source?.OriginalString.Contains("Strings.", StringComparison.Ordinal) == true);
        var next = new ResourceDictionary { Source = new Uri($"pack://application:,,,/Resources/Strings.{code}.xaml", UriKind.Absolute) };
        if (current is null) dictionaries.Add(next);
        else dictionaries[dictionaries.IndexOf(current)] = next;
        CurrentLanguage = code;
    }
}
