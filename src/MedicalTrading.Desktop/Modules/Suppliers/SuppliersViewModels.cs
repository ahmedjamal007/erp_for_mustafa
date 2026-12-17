using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MedicalTrading.ApiClient;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Contracts.Suppliers;
using MedicalTrading.Contracts.Treasury;
using MedicalTrading.Desktop.Core;
using MedicalTrading.Desktop.Modules.Inventory;
using MedicalTrading.Reporting.Excel;
using MedicalTrading.Reporting.Pdf;

namespace MedicalTrading.Desktop.Modules.Suppliers;

/// <summary>A tab of the Suppliers page; loaded the first time it is opened.</summary>
public interface ISuppliersTab
{
    string Title { get; }
    Task LoadAsync();
}

/// <summary>
/// Suppliers and purchases (plan 11, step 11a): suppliers, purchase invoices, pay a supplier, payments, supplier statement, import.
/// Each tab is shown only to users with its permission.
/// </summary>
public sealed partial class SuppliersPageViewModel : ObservableObject
{
    private readonly HashSet<ISuppliersTab> _loaded = [];
    private readonly SupplierPayViewModel? _pay;
    private readonly SupplierStatementViewModel? _statement;
    private readonly PurchaseInvoicesViewModel _invoices;

    public SuppliersPageViewModel(AuthSession session, SuppliersListViewModel suppliers, PurchaseInvoicesViewModel invoices,
        SupplierPayViewModel pay, SupplierPaymentsViewModel payments, SupplierStatementViewModel statement, SupplierImportViewModel import)
    {
        _invoices = invoices;
        List<ISuppliersTab> tabs = [suppliers, invoices];
        if (session.Has(Permissions.Suppliers.Pay))
        {
            _pay = pay;
            tabs.Add(pay);
        }
        tabs.Add(payments);
        if (session.Has(Permissions.Suppliers.Statement))
        {
            _statement = statement;
            tabs.Add(statement);
        }
        if (session.Has(Permissions.Suppliers.Manage)) tabs.Add(import);
        Tabs = tabs;
        SelectedTab = suppliers;
        suppliers.StatementRequested += (_, id) => _ = ShowStatementAsync(id);
        suppliers.PayRequested += (_, id) => _ = ShowPayAsync(id);
        suppliers.NewInvoiceRequested += (_, id) => _ = invoices.NewInvoiceAsync(id);
        invoices.PayRequested += (_, id) => _ = ShowPayAsync(id);
        pay.Paid += (_, _) => payments.Refresh();
        statement.InvoiceRequested += (_, id) => _ = _invoices.OpenInvoiceAsync(id);
    }

    public IReadOnlyList<ISuppliersTab> Tabs { get; }

    [ObservableProperty] public partial ISuppliersTab? SelectedTab { get; set; }

    partial void OnSelectedTabChanged(ISuppliersTab? value)
    {
        if (value is not null && _loaded.Add(value)) _ = value.LoadAsync();
    }

    private Task ShowStatementAsync(long supplierId)
    {
        if (_statement is null) return Task.CompletedTask;
        _loaded.Add(_statement);
        SelectedTab = _statement;
        return _statement.ShowSupplierAsync(supplierId);
    }

    private async Task ShowPayAsync(long supplierId)
    {
        if (_pay is null) return;
        if (_loaded.Add(_pay)) await _pay.LoadAsync();
        SelectedTab = _pay;
        await _pay.ShowSupplierAsync(supplierId);
    }
}

internal static class SupTexts
{
    public static string Balance(LocalizationService loc, decimal sdg, decimal? usd) =>
        usd is { } u
            ? string.Format(CultureInfo.CurrentCulture, loc["Sup.BalanceBoth"], Numbers.Money(sdg), Numbers.Money(u))
            : string.Format(CultureInfo.CurrentCulture, loc["Sup.BalanceSdgOnly"], Numbers.Money(sdg));

    public static PartySuggestion Suggestion(SupplierLookupDto s) =>
        new(s.Id, s.Name, string.Join("  ·  ", new[] { s.Code, s.Phone }.Where(x => !string.IsNullOrEmpty(x))), null, Numbers.Money(s.BalanceSdg), s);

    public static string Currency(CurrencyDto currency) => currency == CurrencyDto.Usd ? "USD" : "SDG";

    public static string Date(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}

/// <summary>Suppliers tab: list with balances and what is due, add / edit, and shortcuts to pay, statement and a new invoice.</summary>
public sealed partial class SuppliersListViewModel(SuppliersApi api, AuthSession session, LocalizationService loc) : ViewModelBase, ISuppliersTab
{
    private int _version;

    public event EventHandler<long>? StatementRequested;
    public event EventHandler<long>? PayRequested;
    public event EventHandler<long?>? NewInvoiceRequested;

    public string Title => loc["Sup.Tab.Suppliers"];
    public bool CanManage => session.Has(Permissions.Suppliers.Manage);
    public bool CanPay => session.Has(Permissions.Suppliers.Pay);
    public bool CanSeeStatement => session.Has(Permissions.Suppliers.Statement);
    public bool CanCreateInvoice => session.Has(Permissions.Purchases.InvoicesCreate);
    public IReadOnlyList<CurrencyDto> Currencies { get; } = [CurrencyDto.Sdg, CurrencyDto.Usd];

    public ObservableCollection<SupplierListItemDto> Suppliers { get; } = [];

    [ObservableProperty] public partial string? Search { get; set; }
    [ObservableProperty] public partial bool IncludeInactive { get; set; }
    [ObservableProperty] public partial bool WithBalanceOnly { get; set; }
    [ObservableProperty] public partial bool DueOnly { get; set; }
    [ObservableProperty] public partial SupplierListItemDto? Selected { get; set; }
    [ObservableProperty] public partial string? TotalText { get; set; }

    [ObservableProperty] public partial bool HasSupplier { get; set; }
    [ObservableProperty] public partial long? EditId { get; set; }
    [ObservableProperty] public partial string? Code { get; set; }
    [ObservableProperty] public partial string? Name { get; set; }
    [ObservableProperty] public partial string? Phone { get; set; }
    [ObservableProperty] public partial string? ContactPerson { get; set; }
    [ObservableProperty] public partial string? Address { get; set; }
    [ObservableProperty] public partial CurrencyDto DefaultCurrency { get; set; } = CurrencyDto.Sdg;
    [ObservableProperty] public partial string? PaymentTermsText { get; set; }
    [ObservableProperty] public partial string? Notes { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; } = true;
    [ObservableProperty] public partial string? BalanceText { get; set; }
    [ObservableProperty] public partial string? StatusMessage { get; set; }

    public bool IsSaved => EditId is not null;

    partial void OnEditIdChanged(long? value) => OnPropertyChanged(nameof(IsSaved));

    public Task LoadAsync() => RunAsync(LoadListAsync, loc);

    [RelayCommand]
    private Task FindAsync() => RunAsync(LoadListAsync, loc);

    partial void OnSelectedChanged(SupplierListItemDto? value)
    {
        if (value is not null) _ = RunAsync(() => ShowAsync(value.Id), loc);
    }

    [RelayCommand]
    private void New()
    {
        Selected = null;
        EditId = null;
        _version = 0;
        Code = loc["Inv.NewCode"];
        Name = Phone = ContactPerson = Address = Notes = BalanceText = null;
        DefaultCurrency = CurrencyDto.Sdg;
        PaymentTermsText = "0";
        IsActive = true;
        StatusMessage = ErrorMessage = null;
        HasSupplier = true;
    }

    [RelayCommand]
    private Task SaveAsync()
    {
        StatusMessage = null;
        if (!int.TryParse(PaymentTermsText?.Trim() is { Length: > 0 } t ? t : "0", NumberStyles.None, CultureInfo.InvariantCulture, out var terms))
        {
            ErrorMessage = loc["Sup.InvalidTerms"];
            return Task.CompletedTask;
        }
        return RunAsync(async () =>
        {
            var saved = await api.SaveAsync(EditId, new SaveSupplierRequest(Name ?? "", Phone, ContactPerson, Address, DefaultCurrency, terms, Notes,
                IsActive, _version));
            await LoadListAsync();
            await ShowAsync(saved.Id);
            StatusMessage = string.Format(CultureInfo.CurrentCulture, loc["Sup.Saved"], saved.Code);
        }, loc);
    }

    [RelayCommand]
    private void OpenStatement()
    {
        if (EditId is { } id) StatementRequested?.Invoke(this, id);
    }

    [RelayCommand]
    private void Pay()
    {
        if (EditId is { } id) PayRequested?.Invoke(this, id);
    }

    [RelayCommand]
    private void NewInvoice() => NewInvoiceRequested?.Invoke(this, EditId);

    private async Task LoadListAsync()
    {
        var page = await api.SearchAsync(Search, IncludeInactive, WithBalanceOnly, DueOnly);
        Suppliers.Clear();
        foreach (var s in page.Items) Suppliers.Add(s);
        TotalText = string.Format(CultureInfo.CurrentCulture, loc["Sup.Count"], page.Items.Count, page.TotalCount,
            Numbers.Money(page.Items.Sum(s => s.BalanceSdg)));
    }

    private async Task ShowAsync(long id)
    {
        var s = await api.GetAsync(id);
        EditId = s.Id;
        _version = s.Version;
        Code = s.Code;
        Name = s.Name;
        Phone = s.Phone;
        ContactPerson = s.ContactPerson;
        Address = s.Address;
        DefaultCurrency = s.DefaultCurrency;
        PaymentTermsText = s.PaymentTermsDays.ToString(CultureInfo.InvariantCulture);
        Notes = s.Notes;
        IsActive = s.IsActive;
        BalanceText = SupTexts.Balance(loc, s.BalanceSdg, s.BalanceUsd);
        HasSupplier = true;
    }
}

/// <summary>One supplier statement line with display texts.</summary>
public sealed record SupplierStatementRow(string When, string Type, string Document, string? Description, decimal Debit, decimal Credit,
    decimal Balance, decimal UsdAmount, decimal Rate, long SourceId, bool IsInvoice);

/// <summary>Supplier statement, كشف حساب مورد (plan 11 §5, A11): every movement of a period, with PDF (and the invoices' lines) and Excel.</summary>
public sealed partial class SupplierStatementViewModel : ViewModelBase, ISuppliersTab
{
    private readonly SuppliersApi _api;
    private readonly LocalizationService _loc;
    private readonly Dialogs _dialogs;
    private readonly IExcelExporter _excel;
    private readonly ISupplierStatementPdf _pdf;
    private SupplierStatementDto? _statement;

    public SupplierStatementViewModel(SuppliersApi api, LocalizationService loc, Dialogs dialogs, IExcelExporter excel, ISupplierStatementPdf pdf)
    {
        _api = api;
        _loc = loc;
        _dialogs = dialogs;
        _excel = excel;
        _pdf = pdf;
        SupplierSearch = new PartySearch(async (q, ct) => [.. (await api.LookupAsync(q, ct)).Select(SupTexts.Suggestion)], loc)
        {
            Hint = loc["Sup.SearchHint"],
        };
        SupplierSearch.Chosen += (_, s) => _ = ShowSupplierAsync(s.Id);
    }

    /// <summary>Asks the page to open this purchase invoice.</summary>
    public event EventHandler<long>? InvoiceRequested;

    public string Title => _loc["Sup.Tab.Statement"];
    public PartySearch SupplierSearch { get; }
    public ObservableCollection<SupplierStatementRow> Lines { get; } = [];

    [ObservableProperty] public partial long? SupplierId { get; set; }
    [ObservableProperty] public partial string? SupplierTitle { get; set; }
    [ObservableProperty] public partial string? BalanceText { get; set; }
    [ObservableProperty] public partial string? PendingText { get; set; }
    [ObservableProperty] public partial DateTime? FromDate { get; set; }
    [ObservableProperty] public partial DateTime? ToDate { get; set; }
    [ObservableProperty] public partial string? Summary { get; set; }

    public bool HasSupplier => SupplierId is not null;

    partial void OnSupplierIdChanged(long? value) => OnPropertyChanged(nameof(HasSupplier));

    public Task LoadAsync() => Task.CompletedTask;

    public Task ShowSupplierAsync(long id)
    {
        SupplierId = id;
        return RunAsync(LoadStatementAsync, _loc);
    }

    [RelayCommand]
    private Task ShowAsync() => SupplierId is null ? Task.CompletedTask : RunAsync(LoadStatementAsync, _loc);

    [RelayCommand]
    private void ClearPeriod()
    {
        FromDate = ToDate = null;
        _ = ShowAsync();
    }

    [RelayCommand]
    private void OpenInvoice(SupplierStatementRow? row)
    {
        if (row is { IsInvoice: true }) InvoiceRequested?.Invoke(this, row.SourceId);
    }

    [RelayCommand]
    private void Export()
    {
        if (_statement is null) return;
        var path = _dialogs.SaveFile(_loc["Common.ExcelFilter"], $"supplier-statement-{_statement.Code}-{Today()}.xlsx");
        if (path is null) return;
        var bytes = _excel.Export(_loc["Sup.Statement"],
            [
                new ExcelColumn<SupplierStatementRow>(_loc["Inv.Col.Date"], r => r.When),
                new ExcelColumn<SupplierStatementRow>(_loc["Inv.Col.Type"], r => r.Type),
                new ExcelColumn<SupplierStatementRow>(_loc["Inv.Col.Document"], r => r.Document),
                new ExcelColumn<SupplierStatementRow>(_loc["Cust.Col.Description"], r => r.Description),
                new ExcelColumn<SupplierStatementRow>(_loc["Sup.Col.Debit"], r => r.Debit, ExcelColumn<SupplierStatementRow>.Money),
                new ExcelColumn<SupplierStatementRow>(_loc["Sup.Col.Credit"], r => r.Credit, ExcelColumn<SupplierStatementRow>.Money),
                new ExcelColumn<SupplierStatementRow>(_loc["Inv.Col.Balance"], r => r.Balance, ExcelColumn<SupplierStatementRow>.Money),
                new ExcelColumn<SupplierStatementRow>(_loc["Cust.Col.Usd"], r => r.UsdAmount, ExcelColumn<SupplierStatementRow>.Money),
                new ExcelColumn<SupplierStatementRow>(_loc["Cust.Col.Rate"], r => r.Rate, "#,##0.####"),
            ],
            Lines,
            new ExcelExportOptions { Title = $"{_loc["Sup.Statement"]}: {SupplierTitle}", Subtitle = Summary, RightToLeft = _loc.IsRightToLeft });
        Write(path, bytes);
    }

    [RelayCommand]
    private Task SavePdfAsync()
    {
        if (_statement is not { } statement) return Task.CompletedTask;
        var path = _dialogs.SaveFile(_loc["Common.PdfFilter"], $"supplier-statement-{statement.Code}-{Today()}.pdf");
        if (path is null) return Task.CompletedTask;
        return RunAsync(async () => Write(path, await Task.Run(() => _pdf.Pdf(statement))), _loc);
    }

    private void Write(string path, byte[] bytes)
    {
        try { File.WriteAllBytes(path, bytes); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorMessage = ex.Message; }
    }

    private static string Today() => DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private async Task LoadStatementAsync()
    {
        if (SupplierId is not { } id) return;
        var s = await _api.GetStatementAsync(id, InvTexts.ToDate(FromDate), InvTexts.ToDate(ToDate));
        _statement = s;
        SupplierTitle = $"{s.Code}  {s.Name}";
        if (string.IsNullOrWhiteSpace(SupplierSearch.SearchText)) SupplierSearch.SetText(s.Name);
        BalanceText = SupTexts.Balance(_loc, s.BalanceSdg, s.TodayRate is > 0 ? decimal.Round(s.BalanceSdg / s.TodayRate.Value, 2) : null);
        PendingText = s.PendingChequesSdg > 0
            ? string.Format(CultureInfo.CurrentCulture, _loc["Sup.PendingCheques"], Numbers.Money(s.PendingChequesSdg)) : null;
        Lines.Clear();
        foreach (var l in s.Lines)
            Lines.Add(new SupplierStatementRow(SupTexts.Date(l.EntryDateUtc), _loc[$"Sup.Entry.{l.EntryType}"], l.DocumentNumber, l.Description,
                l.DebitSdg, l.CreditSdg, l.BalanceSdg, l.UsdAmount, l.ExchangeRate, l.SourceId,
                l.EntryType is SupplierEntryTypeDto.Invoice or SupplierEntryTypeDto.InvoiceChanged or SupplierEntryTypeDto.InvoiceCancelled));
        Summary = string.Format(CultureInfo.CurrentCulture, _loc["Sup.StatementSummary"], Numbers.Money(s.OpeningBalanceSdg),
            Numbers.Money(s.TotalCreditSdg), Numbers.Money(s.TotalDebitSdg), SupTexts.Balance(_loc, s.ClosingBalanceSdg, s.ClosingBalanceUsd));
    }
}

/// <summary>Supplier list import from Excel (plan 11 §3): name, phone, contact, address, currency, payment terms. No balances.</summary>
public sealed partial class SupplierImportViewModel(SuppliersApi api, LocalizationService loc, Dialogs dialogs, IExcelExporter excel)
    : ViewModelBase, ISuppliersTab
{
    private List<SupplierImportRow> _rows = [];
    private Guid _requestId;

    public string Title => loc["Sup.Tab.Import"];
    public ObservableCollection<ImportRowError> Errors { get; } = [];

    [ObservableProperty] public partial string? FileName { get; set; }
    [ObservableProperty] public partial string? SummaryText { get; set; }
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(ImportCommand))] public partial bool IsValid { get; set; }
    [ObservableProperty] public partial string? StatusMessage { get; set; }

    public Task LoadAsync() => Task.CompletedTask;

    [RelayCommand]
    private void DownloadTemplate()
    {
        var path = dialogs.SaveFile(loc["Common.ExcelFilter"], "suppliers-template.xlsx");
        if (path is null) return;
        string[] example = ["شركة النيل للأدوية", "0912 345 678", "أحمد", "الخرطوم بحري", "SDG", "30"];
        var bytes = excel.Export("Suppliers",
            [
                new ExcelColumn<string[]>("Name (الاسم)", r => r[0]),
                new ExcelColumn<string[]>("Phone (الهاتف)", r => r[1]),
                new ExcelColumn<string[]>("Contact (المسؤول)", r => r[2]),
                new ExcelColumn<string[]>("Address (العنوان)", r => r[3]),
                new ExcelColumn<string[]>("Currency (العملة)", r => r[4]),
                new ExcelColumn<string[]>("Terms (مدة السداد)", r => r[5]),
            ],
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
            _rows = [.. ExcelReader.Read(stream).Select(r => new SupplierImportRow(r.RowNumber, r["Name"], r["Phone"], r["Contact"], r["Address"],
                r["Currency"], r["Terms"]))];
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException)
        {
            ErrorMessage = loc["Inv.FileUnreadable"] + " " + ex.Message;
            return Task.CompletedTask;
        }
        FileName = path;
        _requestId = Guid.NewGuid(); // one id per file: importing twice creates the suppliers once
        return RunAsync(async () => Show(await api.ValidateImportAsync(new SupplierImportRequest(_rows, _requestId))), loc);
    }

    [RelayCommand(CanExecute = nameof(IsValid))]
    private Task ImportAsync()
    {
        if (!dialogs.Confirm(string.Format(CultureInfo.CurrentCulture, loc["Sup.ConfirmImport"], _rows.Count))) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            var result = await api.ImportAsync(new SupplierImportRequest(_rows, _requestId));
            Show(result);
            if (result.Imported > 0)
            {
                IsValid = false;
                StatusMessage = string.Format(CultureInfo.CurrentCulture, loc["Sup.Imported"], result.Imported);
            }
        }, loc);
    }

    private void Show(SupplierImportResult result)
    {
        Errors.Clear();
        foreach (var e in result.Errors) Errors.Add(e);
        IsValid = result.IsValid && result.Imported == 0;
        SummaryText = result.IsValid
            ? string.Format(CultureInfo.CurrentCulture, loc["Sup.ImportReady"], result.RowCount)
            : string.Format(CultureInfo.CurrentCulture, loc["Inv.ImportErrors"], result.Errors.Count, result.RowCount);
    }
}
