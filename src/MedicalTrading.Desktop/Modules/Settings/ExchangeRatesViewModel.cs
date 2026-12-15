using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using MedicalTrading.ApiClient;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Contracts.Settings;
using MedicalTrading.Desktop.Core;
using MedicalTrading.Reporting.Excel;

namespace MedicalTrading.Desktop.Modules.Settings;

/// <summary>One history row, with the time converted to this PC's local time.</summary>
public sealed record ExchangeRateRow(DateTime EffectiveFrom, decimal SdgPerUsd, string? Notes, string? EnteredBy)
{
    public string RateText => Numbers.Rate(SdgPerUsd);
}

/// <summary>
/// Exchange-rates tab (plan 03 §2): current rate, "set new rate" (rates.manage), and the
/// append-only history with a date filter and Excel export.
/// </summary>
public sealed partial class ExchangeRatesViewModel(
    ExchangeRatesApi api,
    AuthSession session,
    LocalizationService loc,
    Dialogs dialogs,
    IExcelExporter excel) : ViewModelBase, ISettingsTab
{
    private const int HistoryLimit = PagedRequest.MaxPageSize;

    public string Title => loc["Settings.Tab.Rates"];

    public bool CanManage => session.Has(Permissions.Rates.Manage);

    public ObservableCollection<ExchangeRateRow> History { get; } = [];

    [ObservableProperty]
    public partial bool HasRate { get; set; }

    [ObservableProperty]
    public partial string? CurrentRateText { get; set; }

    [ObservableProperty]
    public partial string? CurrentSetBy { get; set; }

    [ObservableProperty]
    public partial bool IsSetToday { get; set; }

    [ObservableProperty]
    public partial string? NewRateText { get; set; }

    [ObservableProperty]
    public partial string? NewNotes { get; set; }

    [ObservableProperty]
    public partial DateTime? FromDate { get; set; } = DateTime.Today.AddDays(-30);

    [ObservableProperty]
    public partial DateTime? ToDate { get; set; } = DateTime.Today;

    [ObservableProperty]
    public partial string? HistoryInfo { get; set; }

    [ObservableProperty]
    public partial string? StatusMessage { get; set; }

    public Task LoadAsync() => RunAsync(async () =>
    {
        await LoadCurrentAsync();
        await LoadHistoryAsync();
    }, loc);

    [RelayCommand]
    private Task SearchAsync() => RunAsync(LoadHistoryAsync, loc);

    [RelayCommand]
    private Task SetRateAsync()
    {
        StatusMessage = null;
        if (!Numbers.TryParseDecimal(NewRateText, out var rate) || rate <= 0)
        {
            ErrorMessage = loc["Rates.InvalidRate"];
            return Task.CompletedTask;
        }
        if (!dialogs.Confirm(string.Format(CultureInfo.CurrentCulture, loc["Rates.ConfirmSet"], Numbers.Rate(rate))))
            return Task.CompletedTask;

        return RunAsync(async () =>
        {
            await api.SetAsync(rate, NewNotes);
            NewRateText = null;
            NewNotes = null;
            var current = await LoadCurrentAsync();
            await LoadHistoryAsync();
            StatusMessage = loc["Rates.Saved"];
            WeakReferenceMessenger.Default.Send(new ExchangeRateChangedMessage(current));
        }, loc);
    }

    [RelayCommand]
    private void Export()
    {
        StatusMessage = null;
        var path = dialogs.SaveFile(loc["Common.ExcelFilter"],
            $"exchange-rates-{DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.xlsx");
        if (path is null) return;

        var range = $"{FromDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "…"} → {ToDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "…"}";
        var bytes = excel.Export(loc["Settings.Tab.Rates"],
            [
                new ExcelColumn<ExchangeRateRow>(loc["Rates.Col.EffectiveFrom"], r => r.EffectiveFrom, ExcelColumn<ExchangeRateRow>.DateTime),
                new ExcelColumn<ExchangeRateRow>(loc["Rates.Col.Rate"], r => r.SdgPerUsd, "#,##0.####"),
                new ExcelColumn<ExchangeRateRow>(loc["Rates.Col.Notes"], r => r.Notes),
                new ExcelColumn<ExchangeRateRow>(loc["Rates.Col.EnteredBy"], r => r.EnteredBy),
            ],
            History,
            new ExcelExportOptions { Title = loc["Rates.ExportTitle"], Subtitle = range, RightToLeft = loc.IsRightToLeft });
        try
        {
            File.WriteAllBytes(path, bytes);
            StatusMessage = string.Format(CultureInfo.CurrentCulture, loc["Rates.Exported"], path);
        }
        catch (IOException ex)
        {
            ErrorMessage = ex.Message; // e.g. the file is open in Excel
        }
        catch (UnauthorizedAccessException ex)
        {
            ErrorMessage = ex.Message;
        }
    }

    private async Task<CurrentExchangeRateDto> LoadCurrentAsync()
    {
        var current = await api.GetCurrentAsync();
        HasRate = current.Rate is not null;
        IsSetToday = current.IsSetToday;
        CurrentRateText = current.Rate is { } r ? Numbers.Rate(r.SdgPerUsd) : null;
        CurrentSetBy = current.Rate is { } rate
            ? string.Format(CultureInfo.CurrentCulture, loc["Rates.SetBy"], rate.EnteredByName ?? "-",
                rate.EffectiveFromUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture))
            : null;
        return current;
    }

    private async Task LoadHistoryAsync()
    {
        var page = await api.GetHistoryAsync(new ExchangeRateQuery
        {
            From = FromDate is { } f ? DateOnly.FromDateTime(f) : null,
            To = ToDate is { } t ? DateOnly.FromDateTime(t) : null,
            PageSize = HistoryLimit,
        });
        History.Clear();
        foreach (var r in page.Items)
            History.Add(new ExchangeRateRow(r.EffectiveFromUtc.ToLocalTime(), r.SdgPerUsd, r.Notes, r.EnteredByName));
        HistoryInfo = page.TotalCount > page.Items.Count
            ? string.Format(CultureInfo.CurrentCulture, loc["Rates.Truncated"], page.Items.Count)
            : null;
    }
}
