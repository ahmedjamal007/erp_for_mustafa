using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.Contracts.Sales;
using MedicalTrading.Desktop.Core;

namespace MedicalTrading.Desktop.Modules.Sales;

/// <summary>A pending invoice in the list, with its age in words ("Today", "Yesterday", "3 days").</summary>
public sealed record PendingRow(PendingInvoiceDto Invoice, string SavedAt, string Age, bool IsOld);

/// <summary>
/// Pending invoices (plan 13): invoices saved with "Save invoice", waiting to be reviewed. Every POS user sees all of them (Q1) and may
/// edit (take it into a POS tab), confirm (take it and press Confirm) or delete one. Nothing here touches stock, debt or money.
/// </summary>
public sealed partial class PendingInvoicesViewModel(SalesApi api, LocalizationService loc, Dialogs dialogs) : ViewModelBase, ISalesTab
{
    public string Title => Rows.Count == 0 ? loc["Pos.Pending.Tab"] : $"{loc["Pos.Pending.Tab"]} ({Rows.Count})";

    public ObservableCollection<PendingRow> Rows { get; } = [];

    [ObservableProperty] public partial PendingRow? Selected { get; set; }
    [ObservableProperty] public partial string? Summary { get; set; }

    /// <summary>The invoice was taken: show it in the POS (and press Confirm when <c>Confirm</c> is true).</summary>
    public event EventHandler<(DraftDto Draft, bool Confirm)>? OpenRequested;

    public Task LoadAsync() => RefreshAsync();

    [RelayCommand]
    private Task RefreshAsync() => RunAsync(async () =>
    {
        var list = await api.GetPendingAsync();
        var today = DateTime.Today;
        Rows.Clear();
        foreach (var p in list)
        {
            var saved = p.SavedAtUtc.ToLocalTime();
            var days = (today - saved.Date).Days;
            var age = days <= 0 ? loc["Pos.Pending.Today"] : days == 1 ? loc["Pos.Pending.Yesterday"]
                : string.Format(CultureInfo.CurrentCulture, loc["Pos.Pending.Days"], days);
            Rows.Add(new PendingRow(p, saved.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), age, days > 0));
        }
        Summary = Rows.Count == 0 ? loc["Pos.Pending.Empty"]
            : string.Format(CultureInfo.CurrentCulture, loc["Pos.Pending.Summary"], Rows.Count, Numbers.Money(Rows.Sum(r => r.Invoice.NetSdg)));
        OnPropertyChanged(nameof(Title));
    }, loc);

    [RelayCommand]
    private Task EditAsync(PendingRow? row) => TakeAsync(row, confirm: false);

    [RelayCommand]
    private Task ConfirmAsync(PendingRow? row) => TakeAsync(row, confirm: true);

    private Task TakeAsync(PendingRow? row, bool confirm)
    {
        if ((row ?? Selected) is not { } r) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            try
            {
                var draft = await api.TakePendingAsync(r.Invoice.Id);
                OpenRequested?.Invoke(this, (draft, confirm));
            }
            finally
            {
                await RefreshListQuietlyAsync();
            }
        }, loc);
    }

    [RelayCommand]
    private Task DeleteAsync(PendingRow? row)
    {
        if ((row ?? Selected) is not { } r) return Task.CompletedTask;
        if (!dialogs.Confirm(string.Format(CultureInfo.CurrentCulture, loc["Pos.Pending.ConfirmDelete"], r.Invoice.CustomerName, Numbers.Money(r.Invoice.NetSdg))))
            return Task.CompletedTask;
        return RunAsync(async () =>
        {
            await api.DeleteDraftAsync(r.Invoice.Id);
            await RefreshListQuietlyAsync();
        }, loc);
    }

    /// <summary>Reloads the list inside another command (its errors are that command's).</summary>
    private async Task RefreshListQuietlyAsync()
    {
        try
        {
            var list = await api.GetPendingAsync();
            var gone = Rows.Where(r => list.All(p => p.Id != r.Invoice.Id)).ToList();
            foreach (var r in gone) Rows.Remove(r);
            Summary = Rows.Count == 0 ? loc["Pos.Pending.Empty"]
                : string.Format(CultureInfo.CurrentCulture, loc["Pos.Pending.Summary"], Rows.Count, Numbers.Money(Rows.Sum(x => x.Invoice.NetSdg)));
            OnPropertyChanged(nameof(Title));
        }
        catch (ApiClient.Http.ApiException) { /* the next refresh shows it */ }
        catch (ApiClient.Http.ApiConnectionException) { /* idem */ }
    }
}
