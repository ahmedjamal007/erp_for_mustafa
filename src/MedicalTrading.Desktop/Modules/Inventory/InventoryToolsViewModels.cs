using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MedicalTrading.ApiClient;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Desktop.Core;
using MedicalTrading.Reporting.Excel;

namespace MedicalTrading.Desktop.Modules.Inventory;

public sealed record MovementRow(string When, string Type, string BatchNo, string Expiry, int Quantity, int Balance, string? Document, string? User);

/// <summary>Movement card (كارت صنف) of one product for a period.</summary>
public sealed partial class MovementCardViewModel : ViewModelBase, IInventoryTab
{
    private readonly InventoryApi _api;
    private readonly LocalizationService _loc;
    private readonly Dialogs _dialogs;
    private readonly IExcelExporter _excel;
    private ProductListItemDto? _product;

    public MovementCardViewModel(InventoryApi api, LocalizationService loc, Dialogs dialogs, IExcelExporter excel)
    {
        _api = api;
        _loc = loc;
        _dialogs = dialogs;
        _excel = excel;
        Picker = new ProductPicker(api, loc);
        Picker.Chosen += async (_, p) =>
        {
            _product = p;
            ProductText = $"{p.Code}  {p.NameAr}  ·  {_loc["Inv.Col.RetailPrice"]}: {Numbers.Money(p.RetailPriceSdg)}";
            await ShowAsync();
        };
    }

    public string Title => _loc["Inv.Tab.Movements"];
    public ProductPicker Picker { get; }
    public ObservableCollection<MovementRow> Movements { get; } = [];

    [ObservableProperty] public partial string? ProductText { get; set; }
    [ObservableProperty] public partial DateTime? FromDate { get; set; } = DateTime.Today.AddMonths(-1);
    [ObservableProperty] public partial DateTime? ToDate { get; set; } = DateTime.Today;
    [ObservableProperty] public partial string? OpeningText { get; set; }
    [ObservableProperty] public partial string? ClosingText { get; set; }

    public Task LoadAsync() => Task.CompletedTask;

    [RelayCommand]
    private Task ShowAsync() => _product is null ? Task.CompletedTask : RunAsync(async () =>
    {
        var card = await _api.GetMovementCardAsync(_product.Id, InvTexts.ToDate(FromDate), InvTexts.ToDate(ToDate));
        OpeningText = card.OpeningBalance.ToString("#,##0", CultureInfo.InvariantCulture);
        ClosingText = card.ClosingBalance.ToString("#,##0", CultureInfo.InvariantCulture);
        Movements.Clear();
        foreach (var m in card.Movements)
            Movements.Add(new MovementRow(m.OccurredAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                _loc[$"Inv.Movement.{m.Type}"], InvTexts.Batch(m.BatchNo), InvTexts.ExpiryText(m.ExpiryDate), m.Quantity, m.ProductBalanceAfter,
                m.DocumentNumber, m.UserName));
    }, _loc);

    [RelayCommand]
    private void Export()
    {
        if (_product is null || Movements.Count == 0) return;
        var path = _dialogs.SaveFile(_loc["Common.ExcelFilter"], $"movement-card-{_product.Code}.xlsx");
        if (path is null) return;
        var bytes = _excel.Export(_loc["Inv.Tab.Movements"],
            [
                new ExcelColumn<MovementRow>(_loc["Inv.Col.When"], r => r.When),
                new ExcelColumn<MovementRow>(_loc["Inv.Col.Type"], r => r.Type),
                new ExcelColumn<MovementRow>(_loc["Inv.Col.Batch"], r => r.BatchNo),
                new ExcelColumn<MovementRow>(_loc["Inv.Col.Expiry"], r => r.Expiry),
                new ExcelColumn<MovementRow>(_loc["Inv.Col.Quantity"], r => r.Quantity, ExcelColumn<MovementRow>.Quantity),
                new ExcelColumn<MovementRow>(_loc["Inv.Col.Balance"], r => r.Balance, ExcelColumn<MovementRow>.Quantity),
                new ExcelColumn<MovementRow>(_loc["Inv.Col.Document"], r => r.Document),
                new ExcelColumn<MovementRow>(_loc["Inv.Col.User"], r => r.User),
            ],
            Movements,
            new ExcelExportOptions
            {
                Title = $"{_loc["Inv.Tab.Movements"]}: {ProductText}",
                Subtitle = $"{InvTexts.Date(InvTexts.ToDate(FromDate))} → {InvTexts.Date(InvTexts.ToDate(ToDate))}  ·  {_loc["Inv.Opening"]} {OpeningText}  ·  {_loc["Inv.Closing"]} {ClosingText}",
                RightToLeft = _loc.IsRightToLeft,
            });
        Write(path, bytes);
    }

    private void Write(string path, byte[] bytes)
    {
        try { File.WriteAllBytes(path, bytes); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorMessage = ex.Message; }
    }
}

public enum InventoryReportKind { StockList, Expiring, LowStock }

/// <summary>Reports tab: stock list with value, expiring soon, low stock, with Excel export.</summary>
public sealed partial class InventoryReportsViewModel : ViewModelBase, IInventoryTab
{
    private readonly InventoryApi _api;
    private readonly LocalizationService _loc;
    private readonly Dialogs _dialogs;
    private readonly IExcelExporter _excel;

    public InventoryReportsViewModel(InventoryApi api, AuthSession session, LocalizationService loc, Dialogs dialogs, IExcelExporter excel)
    {
        _api = api;
        _loc = loc;
        _dialogs = dialogs;
        _excel = excel;
        SeeCosts = session.Has(Permissions.Inventory.CostsView);
        Kinds = [.. Enum.GetValues<InventoryReportKind>().Select(k => new Option<InventoryReportKind>(k, loc[$"Inv.Report.{k}"]))];
        Kind = Kinds[0];
    }

    public string Title => _loc["Inv.Tab.Reports"];
    public bool SeeCosts { get; }
    public IReadOnlyList<Option<InventoryReportKind>> Kinds { get; }
    public ObservableCollection<StockListRowDto> StockRows { get; } = [];
    public ObservableCollection<ExpiringBatchDto> ExpiringRows { get; } = [];
    public ObservableCollection<LowStockRowDto> LowStockRows { get; } = [];

    [ObservableProperty] public partial Option<InventoryReportKind> Kind { get; set; }
    [ObservableProperty] public partial bool IncludeInactive { get; set; }
    [ObservableProperty] public partial string? WithinDaysText { get; set; }
    [ObservableProperty] public partial string? SummaryText { get; set; }

    public bool IsStockList => Kind.Value == InventoryReportKind.StockList;
    public bool IsExpiring => Kind.Value == InventoryReportKind.Expiring;
    public bool IsLowStock => Kind.Value == InventoryReportKind.LowStock;

    partial void OnKindChanged(Option<InventoryReportKind> value)
    {
        OnPropertyChanged(nameof(IsStockList));
        OnPropertyChanged(nameof(IsExpiring));
        OnPropertyChanged(nameof(IsLowStock));
        _ = RunAsync(LoadCoreAsync, _loc);
    }

    public Task LoadAsync() => RunAsync(LoadCoreAsync, _loc);

    [RelayCommand]
    private Task RefreshAsync() => RunAsync(LoadCoreAsync, _loc);

    private async Task LoadCoreAsync()
    {
        switch (Kind.Value)
        {
            case InventoryReportKind.StockList:
                var stock = await _api.GetStockListAsync(IncludeInactive);
                StockRows.Clear();
                foreach (var r in stock) StockRows.Add(r);
                SummaryText = string.Format(CultureInfo.CurrentCulture, _loc["Inv.StockSummary"], stock.Count,
                    Numbers.Money(stock.Sum(r => r.RetailValueSdg)),
                    SeeCosts ? Numbers.Money(stock.Sum(r => r.CostValueSdg ?? 0)) : "-");
                break;
            case InventoryReportKind.Expiring:
                int? days = int.TryParse(WithinDaysText?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var d) ? d : null;
                var expiring = await _api.GetExpiringAsync(days);
                ExpiringRows.Clear();
                foreach (var r in expiring) ExpiringRows.Add(r);
                SummaryText = string.Format(CultureInfo.CurrentCulture, _loc["Inv.ExpiringSummary"], expiring.Count(r => r.State == ExpiryStateDto.Expired),
                    expiring.Count(r => r.State == ExpiryStateDto.ExpiringSoon));
                break;
            case InventoryReportKind.LowStock:
                var low = await _api.GetLowStockAsync();
                LowStockRows.Clear();
                foreach (var r in low) LowStockRows.Add(r);
                SummaryText = string.Format(CultureInfo.CurrentCulture, _loc["Inv.LowStockSummary"], low.Count);
                break;
        }
    }

    [RelayCommand]
    private void Export()
    {
        var path = _dialogs.SaveFile(_loc["Common.ExcelFilter"],
            $"{Kind.Value.ToString().ToLowerInvariant()}-{DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.xlsx");
        if (path is null) return;
        var options = new ExcelExportOptions { Title = Kind.Text, Subtitle = SummaryText, RightToLeft = _loc.IsRightToLeft };
        string L(string key) => _loc[key];
        byte[] bytes = Kind.Value switch
        {
            InventoryReportKind.StockList => _excel.Export(Kind.Text,
                [
                    new ExcelColumn<StockListRowDto>(L("Inv.Col.Code"), r => r.Code),
                    new ExcelColumn<StockListRowDto>(L("Inv.Col.Name"), r => r.NameAr),
                    new ExcelColumn<StockListRowDto>(L("Inv.Col.Category"), r => r.Category),
                    new ExcelColumn<StockListRowDto>(L("Inv.Col.Quantity"), r => r.Quantity, ExcelColumn<StockListRowDto>.Quantity),
                    new ExcelColumn<StockListRowDto>(L("Inv.Col.RetailPrice"), r => r.RetailPriceSdg, ExcelColumn<StockListRowDto>.Money),
                    new ExcelColumn<StockListRowDto>(L("Inv.Col.RetailValue"), r => r.RetailValueSdg, ExcelColumn<StockListRowDto>.Money),
                    new ExcelColumn<StockListRowDto>(L("Inv.Col.CostValue"), r => r.CostValueSdg, ExcelColumn<StockListRowDto>.Money),
                ], StockRows, options),
            InventoryReportKind.Expiring => _excel.Export(Kind.Text,
                [
                    new ExcelColumn<ExpiringBatchDto>(L("Inv.Col.Code"), r => r.Code),
                    new ExcelColumn<ExpiringBatchDto>(L("Inv.Col.Name"), r => r.NameAr),
                    new ExcelColumn<ExpiringBatchDto>(L("Inv.Col.Batch"), r => InvTexts.Batch(r.BatchNo)),
                    new ExcelColumn<ExpiringBatchDto>(L("Inv.Col.Expiry"), r => r.ExpiryDate, ExcelColumn<ExpiringBatchDto>.Date),
                    new ExcelColumn<ExpiringBatchDto>(L("Inv.Col.DaysLeft"), r => r.DaysLeft),
                    new ExcelColumn<ExpiringBatchDto>(L("Inv.Col.Quantity"), r => r.Quantity, ExcelColumn<ExpiringBatchDto>.Quantity),
                ], ExpiringRows, options),
            _ => _excel.Export(Kind.Text,
                [
                    new ExcelColumn<LowStockRowDto>(L("Inv.Col.Code"), r => r.Code),
                    new ExcelColumn<LowStockRowDto>(L("Inv.Col.Name"), r => r.NameAr),
                    new ExcelColumn<LowStockRowDto>(L("Inv.Col.Category"), r => r.Category),
                    new ExcelColumn<LowStockRowDto>(L("Inv.Col.Quantity"), r => r.Quantity, ExcelColumn<LowStockRowDto>.Quantity),
                    new ExcelColumn<LowStockRowDto>(L("Inv.Col.MinStock"), r => r.MinStockQty, ExcelColumn<LowStockRowDto>.Quantity),
                ], LowStockRows, options),
        };
        try { File.WriteAllBytes(path, bytes); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorMessage = ex.Message; }
    }
}

/// <summary>Opening stock import (plan 06 §5): template, read the file, check every row on the server, then import all or nothing.</summary>
public sealed partial class OpeningImportViewModel(InventoryApi api, LocalizationService loc, Dialogs dialogs, IExcelExporter excel)
    : ViewModelBase, IInventoryTab
{
    /// <summary>Column keys of the template (the text before the space is what the reader matches).</summary>
    private static readonly (string Key, string Arabic)[] Columns =
    [
        ("Code", "الكود"), ("Barcode", "الباركود"), ("NameAr", "الاسم بالعربي"), ("NameEn", "الاسم بالإنجليزي"), ("Category", "الفئة"),
        ("RetailPrice", "سعر البيع"), ("BatchNo", "رقم التشغيلة"), ("ExpiryDate", "تاريخ الانتهاء - فارغ إذا لم يكن له صلاحية"), ("Quantity", "الكمية"), ("BuyingPrice", "سعر الشراء"),
    ];

    private List<OpeningStockRow> _rows = [];
    private Guid _requestId;

    public string Title => loc["Inv.Tab.Import"];
    public ObservableCollection<ImportRowError> Errors { get; } = [];

    [ObservableProperty] public partial string? FileName { get; set; }
    [ObservableProperty] public partial string? SummaryText { get; set; }
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(ImportCommand))] public partial bool IsValid { get; set; }
    [ObservableProperty] public partial string? StatusMessage { get; set; }

    public Task LoadAsync() => Task.CompletedTask;

    [RelayCommand]
    private void DownloadTemplate()
    {
        var path = dialogs.SaveFile(loc["Common.ExcelFilter"], "opening-stock-template.xlsx");
        if (path is null) return;
        string[] example = ["", "6281000000017", "قفازات طبية", "Medical gloves", "Gloves", "150", "L2024-07", "2027-06-30", "100", "95.5"];
        var bytes = excel.Export("Opening stock",
            [.. Columns.Select((c, i) => new ExcelColumn<string[]>($"{c.Key} ({c.Arabic})", r => r[i]))],
            [example]);
        try { File.WriteAllBytes(path, bytes); StatusMessage = loc["Inv.TemplateSaved"]; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorMessage = ex.Message; }
    }

    [RelayCommand]
    private Task ChooseFileAsync()
    {
        var path = dialogs.OpenFile(loc["Common.ExcelFilter"]);
        if (path is null) return Task.CompletedTask;
        StatusMessage = null;
        Errors.Clear();
        IsValid = false;
        try
        {
            using var stream = File.OpenRead(path);
            _rows = [.. ExcelReader.Read(stream).Select(r => new OpeningStockRow(r.RowNumber, r["Code"], r["Barcode"], r["NameAr"], r["NameEn"],
                r["Category"], r["RetailPrice"], r["BatchNo"], r["ExpiryDate"], r["Quantity"], r["BuyingPrice"]))];
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException)
        {
            ErrorMessage = loc["Inv.FileUnreadable"] + " " + ex.Message;
            return Task.CompletedTask;
        }
        FileName = path;
        _requestId = Guid.NewGuid(); // one id per file: importing twice cannot add the stock twice
        return RunAsync(async () =>
        {
            var result = await api.ValidateOpeningStockAsync(new OpeningStockImportRequest(_rows, _requestId));
            Show(result);
        }, loc);
    }

    [RelayCommand(CanExecute = nameof(IsValid))]
    private Task ImportAsync()
    {
        if (!dialogs.Confirm(string.Format(CultureInfo.CurrentCulture, loc["Inv.ConfirmImport"], _rows.Count))) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            var result = await api.ImportOpeningStockAsync(new OpeningStockImportRequest(_rows, _requestId));
            Show(result);
            if (result.ReceiptNumber is { } number)
            {
                IsValid = false;
                StatusMessage = string.Format(CultureInfo.CurrentCulture, loc["Inv.Imported"], _rows.Count, number);
            }
        }, loc);
    }

    private void Show(OpeningStockImportResult result)
    {
        Errors.Clear();
        foreach (var e in result.Errors) Errors.Add(e);
        IsValid = result.IsValid;
        SummaryText = result.IsValid
            ? string.Format(CultureInfo.CurrentCulture, loc["Inv.ImportReady"], result.RowCount, result.NewProducts)
            : string.Format(CultureInfo.CurrentCulture, loc["Inv.ImportErrors"], result.Errors.Count, result.RowCount);
    }
}
