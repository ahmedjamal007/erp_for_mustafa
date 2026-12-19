using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using MedicalTrading.ApiClient;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.ApiClient.Http;
using MedicalTrading.Contracts.Customers;
using MedicalTrading.Contracts.Inventory;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Desktop.Core;
using MedicalTrading.Desktop.Modules.Inventory;
using MedicalTrading.Reporting.Excel;

namespace MedicalTrading.Desktop.Modules.Customers;

/// <summary>The debt alert days changed (from Settings here or on another computer): overdue alerts are reloaded.</summary>
public sealed record CustomerAlertsChangedMessage;

/// <summary>A tab of the Customers page; loaded the first time it is opened.</summary>
public interface ICustomersTab
{
    string Title { get; }
    Task LoadAsync();
}

/// <summary>
/// Customers and debts (plan 09 §8): customers, customer statement (كشف حساب عميل), overdue customers, and the import for users
/// who manage customers. The statement tab is shown to users with customers.statement.
/// </summary>
public sealed partial class CustomersPageViewModel : ObservableObject
{
    private readonly HashSet<ICustomersTab> _loaded = [];
    private readonly CustomerStatementViewModel? _statement;

    public CustomersPageViewModel(AuthSession session, CustomersViewModel customers, CustomerStatementViewModel statement,
        OverdueCustomersViewModel overdue, CustomerImportViewModel import, CustomerDebtPaymentViewModel payment)
    {
        List<ICustomersTab> tabs = [];
        var canView = session.Has(Permissions.Customers.View);
        if (canView) tabs.Add(customers);
        if (session.Has(Permissions.Customers.PaymentsReceive)) tabs.Add(payment);
        if (canView && session.Has(Permissions.Customers.Statement))
        {
            _statement = statement;
            tabs.Add(statement);
        }
        if (canView) tabs.Add(overdue);
        if (canView && session.Has(Permissions.Customers.Manage)) tabs.Add(import);
        Tabs = tabs;
        SelectedTab = tabs.FirstOrDefault();
        customers.StatementRequested += (_, id) => _ = ShowStatementAsync(id);
        overdue.StatementRequested += (_, id) => _ = ShowStatementAsync(id);
    }

    public bool CanSeeStatement => _statement is not null;

    /// <summary>Customers, or only the debt payment tab (a cashier who takes payments).</summary>
    public static bool IsAvailableTo(AuthSession session) =>
        session.Has(Permissions.Customers.View) || session.Has(Permissions.Customers.PaymentsReceive);

    /// <summary>Opens the customer statement tab on this customer (from the customers list or the overdue list).</summary>
    public Task ShowStatementAsync(long customerId)
    {
        if (_statement is null) return Task.CompletedTask;
        _loaded.Add(_statement);
        SelectedTab = _statement;
        return _statement.ShowCustomerAsync(customerId);
    }

    public IReadOnlyList<ICustomersTab> Tabs { get; }

    [ObservableProperty]
    public partial ICustomersTab? SelectedTab { get; set; }

    partial void OnSelectedTabChanged(ICustomersTab? value)
    {
        if (value is not null && _loaded.Add(value)) _ = value.LoadAsync();
    }
}

/// <summary>Customers tab: list with balances, add / edit / delete, balance check.</summary>
public sealed partial class CustomersViewModel(
    CustomersApi api,
    AuthSession session,
    LocalizationService loc,
    Dialogs dialogs) : ViewModelBase, ICustomersTab
{
    private int _version;
    private bool _hasTransactions;

    /// <summary>Asks the page to open the customer statement tab on this customer.</summary>
    public event EventHandler<long>? StatementRequested;

    public string Title => loc["Cust.Tab.Customers"];
    public bool CanManage => session.Has(Permissions.Customers.Manage);
    public bool CanSeeStatement => session.Has(Permissions.Customers.Statement);
    public bool IsAdministrator => session.User?.Roles.Contains(SystemRoles.Administrator) == true;

    public ObservableCollection<CustomerListItemDto> Customers { get; } = [];

    [ObservableProperty] public partial string? Search { get; set; }
    [ObservableProperty] public partial bool IncludeInactive { get; set; }
    [ObservableProperty] public partial bool WithBalanceOnly { get; set; }
    [ObservableProperty] public partial CustomerListItemDto? Selected { get; set; }
    [ObservableProperty] public partial string? TotalText { get; set; }

    [ObservableProperty] public partial bool HasCustomer { get; set; }
    [ObservableProperty] public partial long? EditId { get; set; }
    [ObservableProperty] public partial string? Code { get; set; }
    [ObservableProperty] public partial string? Name { get; set; }
    [ObservableProperty] public partial string? Mobile { get; set; }
    [ObservableProperty] public partial string? Phone2 { get; set; }
    [ObservableProperty] public partial string? Address { get; set; }
    [ObservableProperty] public partial string? Notes { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; } = true;
    [ObservableProperty] public partial string? BalanceText { get; set; }
    [ObservableProperty] public partial string? StatusMessage { get; set; }

    public bool CanDelete => IsAdministrator && EditId is not null && !_hasTransactions;
    public bool CanOpenStatement => CanSeeStatement && EditId is not null;

    public Task LoadAsync() => RunAsync(LoadListAsync, loc);

    [RelayCommand]
    private Task FindAsync() => RunAsync(LoadListAsync, loc);

    partial void OnSelectedChanged(CustomerListItemDto? value)
    {
        if (value is not null) _ = RunAsync(() => ShowAsync(value.Id), loc);
    }

    partial void OnEditIdChanged(long? value) => OnPropertyChanged(nameof(CanOpenStatement));

    [RelayCommand]
    private void New()
    {
        Selected = null;
        EditId = null;
        _version = 0;
        _hasTransactions = false;
        Code = loc["Inv.NewCode"];
        Name = Mobile = Phone2 = Address = Notes = BalanceText = null;
        IsActive = true;
        StatusMessage = ErrorMessage = null;
        HasCustomer = true;
        OnPropertyChanged(nameof(CanDelete));
    }

    [RelayCommand]
    private Task SaveAsync() => RunAsync(async () =>
    {
        StatusMessage = null;
        // Plan 09 C4: the same name is allowed, after a warning.
        if (!string.IsNullOrWhiteSpace(Name))
        {
            var same = await api.FindSameNameAsync(Name, EditId);
            if (same.Count > 0 && !dialogs.Confirm(string.Format(CultureInfo.CurrentCulture, loc["Cust.SameName"], Name,
                    string.Join(", ", same.Select(c => $"{c.Code} {c.Mobile}".Trim())))))
                return;
        }
        var saved = await api.SaveAsync(EditId, new SaveCustomerRequest(Name ?? "", Mobile, Phone2, Address, Notes, IsActive, _version));
        await LoadListAsync();
        await ShowAsync(saved.Id);
        StatusMessage = string.Format(CultureInfo.CurrentCulture, loc["Cust.Saved"], saved.Code);
    }, loc);

    [RelayCommand]
    private Task DeleteAsync()
    {
        if (EditId is not { } id || !dialogs.Confirm(string.Format(CultureInfo.CurrentCulture, loc["Cust.ConfirmDelete"], Name)))
            return Task.CompletedTask;
        return RunAsync(async () =>
        {
            await api.DeleteAsync(id);
            HasCustomer = false;
            EditId = null;
            await LoadListAsync();
            StatusMessage = loc["Cust.Deleted"];
        }, loc);
    }

    /// <summary>Opens the customer statement tab on this customer.</summary>
    [RelayCommand]
    private void OpenStatement()
    {
        if (EditId is { } id) StatementRequested?.Invoke(this, id);
    }

    [RelayCommand]
    private Task CheckBalancesAsync() => RunAsync(async () =>
    {
        var result = await api.CheckBalancesAsync();
        if (result.Mismatches.Count == 0)
            dialogs.Info(string.Format(CultureInfo.CurrentCulture, loc["Cust.BalancesOk"], result.CustomersChecked));
        else
            dialogs.Error(loc["Cust.BalancesWrong"] + Environment.NewLine + string.Join(Environment.NewLine, result.Mismatches.Take(20)));
    }, loc);

    private async Task LoadListAsync()
    {
        var page = await api.SearchAsync(Search, IncludeInactive, WithBalanceOnly);
        Customers.Clear();
        foreach (var c in page.Items) Customers.Add(c);
        TotalText = string.Format(CultureInfo.CurrentCulture, loc["Cust.Count"], page.Items.Count, page.TotalCount);
    }

    private async Task ShowAsync(long id)
    {
        var c = await api.GetAsync(id);
        EditId = c.Id;
        _version = c.Version;
        _hasTransactions = c.HasTransactions;
        Code = c.Code;
        Name = c.Name;
        Mobile = c.Mobile;
        Phone2 = c.Phone2;
        Address = c.Address;
        Notes = c.Notes;
        IsActive = c.IsActive;
        BalanceText = CustTexts.Balance(loc, c.BalanceSdg, c.BalanceUsd);
        HasCustomer = true;
        OnPropertyChanged(nameof(CanDelete));
    }
}

/// <summary>Overdue customers tab (plan 09 §8, D4): most days first; double-click opens the customer statement.</summary>
public sealed partial class OverdueCustomersViewModel : ViewModelBase, ICustomersTab
{
    private readonly CustomersApi _api;
    private readonly LocalizationService _loc;
    private readonly AuthSession _session;

    public OverdueCustomersViewModel(CustomersApi api, LocalizationService loc, AuthSession session)
    {
        _api = api;
        _loc = loc;
        _session = session;
        WeakReferenceMessenger.Default.Register<OverdueCustomersViewModel, CustomerAlertsChangedMessage>(this, static (r, _) => r.RefreshCommand.Execute(null));
    }

    /// <summary>Asks the page to open the customer statement tab on this customer.</summary>
    public event EventHandler<long>? StatementRequested;

    public string Title => _loc["Cust.Tab.Overdue"];
    public ObservableCollection<OverdueCustomerDto> Customers { get; } = [];

    [ObservableProperty] public partial OverdueCustomerDto? Selected { get; set; }
    [ObservableProperty] public partial string? SummaryText { get; set; }
    /// <summary>"Dollar account": amounts in USD at each invoice's own rate instead of SDG (plan 12 §3.4).</summary>
    [ObservableProperty] public partial bool DollarAccount { get; set; }
    public bool ShowSdg => !DollarAccount;

    partial void OnDollarAccountChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowSdg));
        ShowSummary();
    }

    private void ShowSummary() => SummaryText = Customers.Count == 0
        ? _loc["Cust.NoOverdue"]
        : DollarAccount
            ? string.Format(CultureInfo.CurrentCulture, _loc["Cust.OverdueSummaryUsd"], Customers.Count, Numbers.Money(Customers.Sum(r => r.Overdue.AmountUsd)))
            : string.Format(CultureInfo.CurrentCulture, _loc["Cust.OverdueSummary"], Customers.Count, Numbers.Money(Customers.Sum(r => r.Overdue.AmountSdg)));

    public Task LoadAsync() => RefreshAsync();

    [RelayCommand]
    private Task RefreshAsync() => RunAsync(async () =>
    {
        var rows = await _api.GetOverdueAsync();
        Customers.Clear();
        foreach (var r in rows) Customers.Add(r);
        ShowSummary();
    }, _loc);

    [RelayCommand]
    private void Open(OverdueCustomerDto? row)
    {
        if ((row ?? Selected) is { } customer && _session.Has(Permissions.Customers.Statement))
            StatementRequested?.Invoke(this, customer.Id);
    }
}

/// <summary>One statement line with display texts.</summary>
public sealed record StatementRow(string When, string Type, string Document, string? Description, decimal Debit, decimal Credit, decimal Balance,
    decimal UsdAmount, decimal Rate, long SourceId, bool IsInvoice);

/// <summary>A row of the search dropdown; <see cref="OverdueBadge"/> is the red badge (null when not overdue).</summary>
public sealed record CustomerSuggestion(CustomerLookupDto Customer, string? OverdueBadge, string BalanceText)
{
    public string Name => Customer.Name;
    public string Detail => string.Join("  ·  ", new[] { Customer.Code, Customer.Mobile }.Where(x => !string.IsNullOrEmpty(x)));
}

/// <summary>
/// Customer statement tab, كشف حساب عميل (plan 09 §8.2): search a customer with autocomplete, then see all of the customer's
/// transactions, the overdue warning, and open an invoice.
/// </summary>
public sealed partial class CustomerStatementViewModel : ViewModelBase, ICustomersTab
{
    private readonly CustomersApi _api;
    private readonly LocalizationService _loc;
    private readonly Dialogs _dialogs;
    private readonly IExcelExporter _excel;
    private CancellationTokenSource? _typing;
    private bool _settingText;

    private readonly Sales.InvoicePrinter _printer;

    public CustomerStatementViewModel(CustomersApi api, LocalizationService loc, Dialogs dialogs, IExcelExporter excel, Sales.InvoicePrinter printer)
    {
        _printer = printer;
        _api = api;
        _loc = loc;
        _dialogs = dialogs;
        _excel = excel;
        WeakReferenceMessenger.Default.Register<CustomerStatementViewModel, CustomerAlertsChangedMessage>(this, static (r, _) => r.Reload());
    }

    public string Title => _loc["Cust.Tab.Statement"];

    public Task LoadAsync() => Task.CompletedTask;

    public ObservableCollection<CustomerSuggestion> Suggestions { get; } = [];
    public ObservableCollection<StatementRow> Lines { get; } = [];

    [ObservableProperty] public partial string? SearchText { get; set; }
    [ObservableProperty] public partial bool IsSuggestionsOpen { get; set; }
    [ObservableProperty] public partial CustomerSuggestion? HighlightedSuggestion { get; set; }
    [ObservableProperty] public partial string? NoMatchText { get; set; }

    [ObservableProperty] public partial long? CustomerId { get; set; }
    [ObservableProperty] public partial string? CustomerTitle { get; set; }
    [ObservableProperty] public partial string? CustomerDetail { get; set; }
    /// <summary>R23: the balance in SDG first, then in USD on its own line (at each open invoice's own rate, never today's).</summary>
    [ObservableProperty] public partial string? BalanceSdgText { get; set; }
    [ObservableProperty] public partial string? BalanceUsdText { get; set; }
    [ObservableProperty] public partial string? OverdueWarning { get; set; }
    [ObservableProperty] public partial DateTime? FromDate { get; set; }
    [ObservableProperty] public partial DateTime? ToDate { get; set; }
    [ObservableProperty] public partial string? Summary { get; set; }

    public bool HasCustomer => CustomerId is not null;

    partial void OnCustomerIdChanged(long? value) => OnPropertyChanged(nameof(HasCustomer));

    partial void OnSearchTextChanged(string? value)
    {
        if (_settingText) return;
        _typing?.Cancel();
        _typing = new CancellationTokenSource();
        _ = SuggestAsync(value, _typing.Token);
    }

    /// <summary>Waits until typing pauses, then shows matching customers in the dropdown.</summary>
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
            var rows = await _api.LookupAsync(text, ct);
            if (ct.IsCancellationRequested) return;
            Suggestions.Clear();
            foreach (var c in rows)
                Suggestions.Add(new CustomerSuggestion(c,
                    c.Overdue is { } o ? string.Format(CultureInfo.CurrentCulture, _loc["Cust.OverdueBadge"], o.Days) : null,
                    Numbers.Money(c.BalanceSdg)));
            HighlightedSuggestion = Suggestions.FirstOrDefault();
            IsSuggestionsOpen = Suggestions.Count > 0;
            NoMatchText = Suggestions.Count == 0 ? _loc["Cust.NoMatch"] : null;
            ErrorMessage = null;
        }
        catch (OperationCanceledException) { /* the user kept typing */ }
        catch (ApiConnectionException ex) { ErrorMessage = string.Format(CultureInfo.CurrentCulture, _loc["Error.Connection"], ex.Server); }
        catch (ApiException ex) { ErrorMessage = ex.Message; }
    }

    /// <summary>Picks a customer from the dropdown (click, or Enter on the highlighted row).</summary>
    public void Choose(CustomerSuggestion? suggestion)
    {
        if ((suggestion ?? HighlightedSuggestion) is not { } chosen) return;
        IsSuggestionsOpen = false;
        _typing?.Cancel();
        SetSearchText(chosen.Customer.Name);
        _ = ShowCustomerAsync(chosen.Customer.Id);
    }

    public void MoveHighlight(int step)
    {
        if (Suggestions.Count == 0) return;
        var index = HighlightedSuggestion is null ? -1 : Suggestions.IndexOf(HighlightedSuggestion);
        HighlightedSuggestion = Suggestions[Math.Clamp(index + step, 0, Suggestions.Count - 1)];
        IsSuggestionsOpen = true;
    }

    public void CloseSuggestions() => IsSuggestionsOpen = false;

    /// <summary>Opens a customer (also from the customers tab and the overdue list).</summary>
    public Task ShowCustomerAsync(long id)
    {
        CustomerId = id;
        return RunAsync(LoadStatementAsync, _loc);
    }

    [RelayCommand]
    private Task ShowAsync() => CustomerId is null ? Task.CompletedTask : RunAsync(LoadStatementAsync, _loc);

    [RelayCommand]
    private void ClearPeriod()
    {
        FromDate = ToDate = null;
        _ = ShowAsync();
    }

    /// <summary>The invoice pop-up with its details (plan 10 §6, R14 first part).</summary>
    [RelayCommand]
    private Task OpenInvoiceAsync(StatementRow? row) => row is { IsInvoice: true } ? _printer.ShowInvoiceAsync(row.SourceId) : Task.CompletedTask;

    [RelayCommand]
    private void Export()
    {
        if (Lines.Count == 0) return;
        var path = _dialogs.SaveFile(_loc["Common.ExcelFilter"], $"statement-{CustomerTitle}-{DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.xlsx");
        if (path is null) return;
        var bytes = _excel.Export(_loc["Cust.Statement"],
            [
                new ExcelColumn<StatementRow>(_loc["Inv.Col.Date"], r => r.When),
                new ExcelColumn<StatementRow>(_loc["Inv.Col.Type"], r => r.Type),
                new ExcelColumn<StatementRow>(_loc["Inv.Col.Document"], r => r.Document),
                new ExcelColumn<StatementRow>(_loc["Cust.Col.Description"], r => r.Description),
                new ExcelColumn<StatementRow>(_loc["Cust.Col.Debit"], r => r.Debit, ExcelColumn<StatementRow>.Money),
                new ExcelColumn<StatementRow>(_loc["Cust.Col.Credit"], r => r.Credit, ExcelColumn<StatementRow>.Money),
                new ExcelColumn<StatementRow>(_loc["Inv.Col.Balance"], r => r.Balance, ExcelColumn<StatementRow>.Money),
                new ExcelColumn<StatementRow>(_loc["Cust.Col.Usd"], r => r.UsdAmount, ExcelColumn<StatementRow>.Money),
                new ExcelColumn<StatementRow>(_loc["Cust.Col.Rate"], r => r.Rate, "#,##0.####"),
            ],
            Lines,
            new ExcelExportOptions { Title = $"{_loc["Cust.Statement"]}: {CustomerTitle}", Subtitle = Summary, RightToLeft = _loc.IsRightToLeft });
        try { File.WriteAllBytes(path, bytes); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorMessage = ex.Message; }
    }

    private void Reload()
    {
        if (CustomerId is not null) _ = ShowAsync();
    }

    private void SetSearchText(string text)
    {
        _settingText = true;
        try { SearchText = text; }
        finally { _settingText = false; }
    }

    private async Task LoadStatementAsync()
    {
        if (CustomerId is not { } id) return;
        var s = await _api.GetStatementAsync(id, InvTexts.ToDate(FromDate), InvTexts.ToDate(ToDate));
        CustomerTitle = $"{s.Code}  {s.Name}";
        CustomerDetail = s.Mobile;
        if (string.IsNullOrWhiteSpace(SearchText)) SetSearchText(s.Name);
        BalanceSdgText = CustTexts.Sdg(_loc, s.BalanceSdg);
        BalanceUsdText = CustTexts.Usd(_loc, s.BalanceUsd); // USD at each invoice's own rate (plan 12 §3)
        OverdueWarning = s.Overdue is { } o
            ? string.Format(CultureInfo.CurrentCulture, _loc["Cust.OverdueWarning"], Numbers.Money(o.AmountSdg), o.Days,
                InvTexts.Date(o.OldestUnpaidDate), s.DebtAlertDays)
            : null;
        Lines.Clear();
        foreach (var l in s.Lines)
            Lines.Add(new StatementRow(l.EntryDateUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                _loc[$"Cust.Entry.{l.EntryType}"], l.DocumentNumber, l.Description, l.DebitSdg, l.CreditSdg, l.BalanceSdg, l.UsdAmount,
                l.ExchangeRate, l.SourceId, l.EntryType == CustomerEntryTypeDto.Invoice));
        Summary = string.Format(CultureInfo.CurrentCulture, _loc["Cust.StatementSummary"], Numbers.Money(s.OpeningBalanceSdg),
            Numbers.Money(s.TotalDebitSdg), Numbers.Money(s.TotalCreditSdg), CustTexts.Balance(_loc, s.ClosingBalanceSdg, s.ClosingBalanceUsd));
    }
}

/// <summary>
/// A customer's balance as two figures, SDG first, then USD (R23). The USD figure is the sum of each open invoice's USD at that invoice's
/// own rate (plan 12 §3); it is never today's rate.
/// </summary>
internal static class CustTexts
{
    public static string Sdg(LocalizationService loc, decimal sdg) =>
        string.Format(CultureInfo.CurrentCulture, loc["Cust.BalanceInSdg"], Numbers.Money(sdg));

    public static string Usd(LocalizationService loc, decimal? usd) =>
        string.Format(CultureInfo.CurrentCulture, loc["Cust.BalanceInUsd"], usd is { } u ? "$ " + Numbers.Money(u) : "-");

    public static string Balance(LocalizationService loc, decimal sdg, decimal? usd) => Sdg(loc, sdg) + "  ·  " + Usd(loc, usd);
}

/// <summary>Customer list import from Excel (plan 09 C7): name, mobile, address. Balances are not imported (Q4).</summary>
public sealed partial class CustomerImportViewModel(CustomersApi api, LocalizationService loc, Dialogs dialogs, IExcelExporter excel)
    : ViewModelBase, ICustomersTab
{
    private List<CustomerImportRow> _rows = [];
    private Guid _requestId;

    public string Title => loc["Cust.Tab.Import"];
    public ObservableCollection<ImportRowError> Errors { get; } = [];

    [ObservableProperty] public partial string? FileName { get; set; }
    [ObservableProperty] public partial string? SummaryText { get; set; }
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(ImportCommand))] public partial bool IsValid { get; set; }
    [ObservableProperty] public partial string? StatusMessage { get; set; }

    public Task LoadAsync() => Task.CompletedTask;

    [RelayCommand]
    private void DownloadTemplate()
    {
        var path = dialogs.SaveFile(loc["Common.ExcelFilter"], "customers-template.xlsx");
        if (path is null) return;
        string[] example = ["صيدلية الشفاء", "0912 345 678", "الخرطوم، شارع 15"];
        var bytes = excel.Export("Customers",
            [
                new ExcelColumn<string[]>("Name (الاسم)", r => r[0]),
                new ExcelColumn<string[]>("Mobile (الجوال)", r => r[1]),
                new ExcelColumn<string[]>("Address (العنوان)", r => r[2]),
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
            _rows = [.. ExcelReader.Read(stream).Select(r => new CustomerImportRow(r.RowNumber, r["Name"], r["Mobile"], r["Address"]))];
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException)
        {
            ErrorMessage = loc["Inv.FileUnreadable"] + " " + ex.Message;
            return Task.CompletedTask;
        }
        FileName = path;
        _requestId = Guid.NewGuid(); // one id per file: importing twice creates the customers once
        return RunAsync(async () => Show(await api.ValidateImportAsync(new CustomerImportRequest(_rows, _requestId))), loc);
    }

    [RelayCommand(CanExecute = nameof(IsValid))]
    private Task ImportAsync()
    {
        if (!dialogs.Confirm(string.Format(CultureInfo.CurrentCulture, loc["Cust.ConfirmImport"], _rows.Count))) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            var result = await api.ImportAsync(new CustomerImportRequest(_rows, _requestId));
            Show(result);
            if (result.Imported > 0)
            {
                IsValid = false;
                StatusMessage = string.Format(CultureInfo.CurrentCulture, loc["Cust.Imported"], result.Imported);
            }
        }, loc);
    }

    private void Show(CustomerImportResult result)
    {
        Errors.Clear();
        foreach (var e in result.Errors) Errors.Add(e);
        IsValid = result.IsValid && result.Imported == 0;
        SummaryText = result.IsValid
            ? string.Format(CultureInfo.CurrentCulture, loc["Cust.ImportReady"], result.RowCount)
            : string.Format(CultureInfo.CurrentCulture, loc["Inv.ImportErrors"], result.Errors.Count, result.RowCount);
    }
}
