using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MedicalTrading.Desktop.Modules.Customers;

/// <summary>Keyboard and mouse handling of the search dropdown: ↑/↓ move, Enter picks, Esc closes, a click picks.</summary>
public partial class CustomerStatementView
{
    public CustomerStatementView() => InitializeComponent();

    private CustomerStatementViewModel? Model => DataContext as CustomerStatementViewModel;

    private void OnLoaded(object sender, RoutedEventArgs e) => SearchBox.Focus();

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (Model is not { } model) return;
        switch (e.Key)
        {
            case Key.Down: model.MoveHighlight(1); e.Handled = true; break;
            case Key.Up: model.MoveHighlight(-1); e.Handled = true; break;
            case Key.Enter when model.IsSuggestionsOpen: model.Choose(null); e.Handled = true; break;
            case Key.Escape: model.CloseSuggestions(); e.Handled = true; break;
        }
        if (e.Handled && model.HighlightedSuggestion is { } row) SuggestionList.ScrollIntoView(row);
    }

    private void OnSuggestionClicked(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { DataContext: CustomerSuggestion suggestion })
        {
            Model?.Choose(suggestion);
            SearchBox.Focus();
            SearchBox.SelectAll();
        }
    }
}
