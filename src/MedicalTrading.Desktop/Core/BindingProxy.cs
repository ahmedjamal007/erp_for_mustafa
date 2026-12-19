using System.Windows;

namespace MedicalTrading.Desktop.Core;

/// <summary>
/// Carries a DataContext to places outside the visual tree, such as a DataGrid column's Visibility:
/// <c>&lt;core:BindingProxy x:Key="Proxy" Data="{Binding}" /&gt;</c> then <c>{Binding Data.X, Source={StaticResource Proxy}}</c>.
/// </summary>
public sealed class BindingProxy : Freezable
{
    public static readonly DependencyProperty DataProperty =
        DependencyProperty.Register(nameof(Data), typeof(object), typeof(BindingProxy), new UIPropertyMetadata(null));

    public object? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    protected override Freezable CreateInstanceCore() => new BindingProxy();
}
