using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MedicalTrading.Desktop.Modules.Customers;

namespace MedicalTrading.Desktop.Modules.Sales;

/// <summary>
/// Keyboard flow of the cashier: F4 customer, F2 product (a barcode scan + Enter adds the item), F9 confirm;
/// in the dropdowns ↑/↓ move, Enter picks, Esc closes.
/// </summary>
public partial class DraftView
{
    public DraftView()
    {
        InitializeComponent();
        Loaded += (_, _) => (Model?.Customer is null ? CustomerBox : ProductBox).Focus();
    }

    private DraftViewModel? Model => DataContext as DraftViewModel;

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.F2: ProductBox.Focus(); ProductBox.SelectAll(); e.Handled = true; break;
            case Key.F4: CustomerBox.Focus(); CustomerBox.SelectAll(); e.Handled = true; break;
            case Key.F9 when Model?.ConfirmCommand.CanExecute(null) == true: Model.ConfirmCommand.Execute(null); e.Handled = true; break;
        }
    }

    private void OnCustomerKeyDown(object sender, KeyEventArgs e)
    {
        if (Model is not { } model) return;
        switch (e.Key)
        {
            case Key.Down: model.MoveCustomerHighlight(1); e.Handled = true; break;
            case Key.Up: model.MoveCustomerHighlight(-1); e.Handled = true; break;
            case Key.Enter when model.IsCustomerListOpen:
                model.ChooseCustomer(null);
                ProductBox.Focus();
                e.Handled = true;
                break;
            case Key.Escape: model.CloseLists(); e.Handled = true; break;
        }
        if (e.Handled && model.HighlightedCustomer is { } row) CustomerList.ScrollIntoView(row);
    }

    private void OnCustomerClicked(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { DataContext: CustomerSuggestion suggestion })
        {
            Model?.ChooseCustomer(suggestion);
            ProductBox.Focus();
        }
    }

    private async void OnProductKeyDown(object sender, KeyEventArgs e)
    {
        if (Model is not { } model) return;
        switch (e.Key)
        {
            case Key.Down: model.MoveProductHighlight(1); e.Handled = true; break;
            case Key.Up: model.MoveProductHighlight(-1); e.Handled = true; break;
            case Key.Escape: model.CloseLists(); e.Handled = true; break;
            case Key.Enter:
                e.Handled = true;
                await model.AddFromSearchAsync();
                ProductBox.Focus();
                return;
        }
        if (e.Handled && model.HighlightedProduct is { } row) ProductList.ScrollIntoView(row);
    }

    private async void OnProductClicked(object sender, MouseButtonEventArgs e)
    {
        if (Model is { } model && e.OriginalSource is FrameworkElement { DataContext: ProductSuggestion suggestion })
        {
            await model.ChooseProductAsync(suggestion);
            ProductBox.Focus();
        }
    }
}
