using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using MedicalTrading.ApiClient.Http;

namespace MedicalTrading.Desktop.Core;

/// <summary>A row of a search dropdown: a supplier, customer or product.</summary>
/// <param name="Badge">Red badge (e.g. overdue days); null for none.</param>
/// <param name="Right">Right-hand text (e.g. the balance).</param>
public sealed record PartySuggestion(long Id, string Name, string? Detail, string? Badge, string? Right, object? Item = null);

/// <summary>
/// Type-ahead search with a dropdown (as in the customer statement): waits until typing pauses, then asks the server.
/// ↑/↓ move, Enter picks, Esc closes (see <see cref="PartySearchBox"/>).
/// </summary>
public sealed partial class PartySearch(Func<string, CancellationToken, Task<IReadOnlyList<PartySuggestion>>> search, LocalizationService loc)
    : ObservableObject
{
    private CancellationTokenSource? _typing;
    private bool _settingText;

    /// <summary>Raised when the user picks a row.</summary>
    public event EventHandler<PartySuggestion>? Chosen;

    public ObservableCollection<PartySuggestion> Suggestions { get; } = [];

    [ObservableProperty] public partial string? SearchText { get; set; }
    [ObservableProperty] public partial bool IsSuggestionsOpen { get; set; }
    [ObservableProperty] public partial PartySuggestion? HighlightedSuggestion { get; set; }
    [ObservableProperty] public partial string? NoMatchText { get; set; }
    [ObservableProperty] public partial string? ErrorMessage { get; set; }
    [ObservableProperty] public partial string? Hint { get; set; }

    /// <summary>Clears the text after a pick (product search), instead of showing the picked name (supplier, customer).</summary>
    public bool ClearAfterPick { get; init; }

    partial void OnSearchTextChanged(string? value)
    {
        if (_settingText) return;
        _typing?.Cancel();
        _typing = new CancellationTokenSource();
        _ = SuggestAsync(value, _typing.Token);
    }

    private async Task SuggestAsync(string? text, CancellationToken ct)
    {
        try
        {
            await Task.Delay(250, ct);
            if (string.IsNullOrWhiteSpace(text))
            {
                Suggestions.Clear();
                IsSuggestionsOpen = false;
                NoMatchText = null;
                return;
            }
            var rows = await search(text, ct);
            if (ct.IsCancellationRequested) return;
            Suggestions.Clear();
            foreach (var r in rows) Suggestions.Add(r);
            HighlightedSuggestion = Suggestions.FirstOrDefault();
            IsSuggestionsOpen = Suggestions.Count > 0;
            NoMatchText = Suggestions.Count == 0 ? loc["Cust.NoMatch"] : null;
            ErrorMessage = null;
        }
        catch (OperationCanceledException) { /* the user kept typing */ }
        catch (ApiConnectionException ex) { ErrorMessage = string.Format(CultureInfo.CurrentCulture, loc["Error.Connection"], ex.Server); }
        catch (ApiException ex) { ErrorMessage = ex.Message; }
    }

    public void Choose(PartySuggestion? suggestion)
    {
        if ((suggestion ?? HighlightedSuggestion) is not { } chosen) return;
        IsSuggestionsOpen = false;
        _typing?.Cancel();
        SetText(ClearAfterPick ? null : chosen.Name);
        NoMatchText = null;
        Chosen?.Invoke(this, chosen);
    }

    public void MoveHighlight(int step)
    {
        if (Suggestions.Count == 0) return;
        var index = HighlightedSuggestion is null ? -1 : Suggestions.IndexOf(HighlightedSuggestion);
        HighlightedSuggestion = Suggestions[Math.Clamp(index + step, 0, Suggestions.Count - 1)];
        IsSuggestionsOpen = true;
    }

    public void Close() => IsSuggestionsOpen = false;

    /// <summary>Shows a text without searching.</summary>
    public void SetText(string? text)
    {
        _settingText = true;
        try { SearchText = text; }
        finally { _settingText = false; }
    }
}
