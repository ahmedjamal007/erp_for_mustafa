using System.Windows;
using System.Windows.Input;

namespace MedicalTrading.Desktop.Core;

/// <summary>The search box of a <see cref="PartySearch"/>: ↑/↓ move, Enter picks, Esc closes, a click picks.</summary>
public partial class PartySearchBox
{
    public PartySearchBox() => InitializeComponent();

    private PartySearch? Model => DataContext as PartySearch;

    public void FocusBox()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (Model is not { } model) return;
        switch (e.Key)
        {
            case Key.Down: model.MoveHighlight(1); e.Handled = true; break;
            case Key.Up: model.MoveHighlight(-1); e.Handled = true; break;
            case Key.Enter when model.IsSuggestionsOpen: model.Choose(null); e.Handled = true; break;
            case Key.Escape: model.Close(); e.Handled = true; break;
        }
        if (e.Handled && model.HighlightedSuggestion is { } row) SuggestionList.ScrollIntoView(row);
    }

    private void OnSuggestionClicked(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { DataContext: PartySuggestion suggestion })
        {
            Model?.Choose(suggestion);
            FocusBox();
        }
    }
}
