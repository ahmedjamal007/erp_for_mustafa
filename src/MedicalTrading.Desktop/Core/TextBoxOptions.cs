using System.Windows;
using System.Windows.Controls;

namespace MedicalTrading.Desktop.Core;

/// <summary>
/// Extra TextBox options. <c>core:TextBoxOptions.HideClearButton="True"</c> hides the "X" (clear) button that the Fluent theme puts inside
/// a focused TextBox (template part "DeleteButton"). Used on the POS cart's quantity, bonus and price boxes (client request 2026-12-19).
/// </summary>
public static class TextBoxOptions
{
    /// <summary>The name of the clear button in the Fluent TextBox template (PresentationFramework.Fluent).</summary>
    private const string ClearButtonPart = "DeleteButton";

    public static readonly DependencyProperty HideClearButtonProperty = DependencyProperty.RegisterAttached(
        "HideClearButton", typeof(bool), typeof(TextBoxOptions), new PropertyMetadata(false, OnHideClearButtonChanged));

    public static bool GetHideClearButton(DependencyObject element) => (bool)element.GetValue(HideClearButtonProperty);

    public static void SetHideClearButton(DependencyObject element, bool value) => element.SetValue(HideClearButtonProperty, value);

    private static void OnHideClearButtonChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box) return;
        box.Loaded -= OnLoaded;
        if (e.NewValue is true)
        {
            box.Loaded += OnLoaded;
            if (box.IsLoaded) Hide(box);
        }
    }

    private static void OnLoaded(object sender, RoutedEventArgs e) => Hide((TextBox)sender);

    private static void Hide(TextBox box)
    {
        box.ApplyTemplate();
        // A local value outranks the template's and the button style's triggers, so it stays hidden when the box gets focus.
        if (box.Template?.FindName(ClearButtonPart, box) is UIElement button)
        {
            button.Visibility = Visibility.Collapsed;
            button.IsHitTestVisible = false;
        }
    }
}
