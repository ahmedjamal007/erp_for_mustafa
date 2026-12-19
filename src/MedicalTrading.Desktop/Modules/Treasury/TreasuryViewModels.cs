using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MedicalTrading.ApiClient;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Contracts.Suppliers;
using MedicalTrading.Contracts.Treasury;
using MedicalTrading.Desktop.Core;
using MedicalTrading.Desktop.Modules.Inventory;
using MedicalTrading.Desktop.Modules.Sales;

namespace MedicalTrading.Desktop.Modules.Treasury;

public interface ITreasuryTab
{
    string Title { get; }
    Task LoadAsync();
}

/// <summary>Treasury basics (plan 10 §2): cash box, bank accounts, banks, incoming cheques. The full treasury comes in its own step.</summary>
public sealed partial class TreasuryPageViewModel : ObservableObject
{
    private readonly HashSet<ITreasuryTab> _loaded = [];

    public TreasuryPageViewModel(AuthSession session, CashBoxViewModel cashBox, BankAccountsViewModel accounts, BanksViewModel banks,
        ChequesViewModel cheques, OutgoingChequesViewModel outgoing)
    {
        List<ITreasuryTab> tabs = [];
        if (session.Has(Permissions.Treasury.View)) tabs.AddRange([cashBox, accounts]);
        if (session.Has(Permissions.Treasury.View) || session.Has(Permissions.Treasury.BanksManage)) tabs.Add(banks);
        if (session.Has(Permissions.Treasury.ChequesView)) tabs.Add(cheques);
        if (session.Has(Permissions.Treasury.View)) tabs.Add(outgoing);
        Tabs = tabs;
        SelectedTab = tabs.FirstOrDefault();
    }

    public static bool IsAvailableTo(AuthSession session) => session.Has(Permissions.Treasury.View)
        || session.Has(Permissions.Treasury.BanksManage) || session.Has(Permissions.Treasury.ChequesView);

    public IReadOnlyList<ITreasuryTab> Tabs { get; }

    [ObservableProperty] public partial ITreasuryTab? SelectedTab { get; set; }

    partial void OnSelectedTabChanged(ITreasuryTab? value)
    {
        if (value is not null && _loaded.Add(value)) _ = value.LoadAsync();
    }
}

/// <summary>A movement row with display texts.</summary>
public sealed record MovementRow(string When, string Type, string Document, string? Description, decimal In, decimal Out, decimal Balance, string? User);

internal static class TreasuryTexts
{
    public static MovementRow Row(TreasuryMovementDto m, LocalizationService loc) => new(
        m.OccurredAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), loc[$"Tre.Movement.{m.Type}"], m.DocumentNumber,
        m.Description, m.Amount > 0 ? m.Amount : 0, m.Amount < 0 ? -m.Amount : 0, m.BalanceAfter, m.UserName);

    public static string Currency(CurrencyDto currency) => currency == CurrencyDto.Usd ? "USD" : "SDG";
}

/// <summary>A cash box in the box picker: "الخزينة الرئيسية — 1,250 SDG".</summary>
public sealed record CashBoxChoice(long Id, string Text);

/// <summary>The SDG and the USD cash box (plan 12 §3b): both balances, and the movements of the chosen box.</summary>
public sealed partial class CashBoxViewModel(TreasuryApi api, LocalizationService loc) : ViewModelBase, ITreasuryTab
{
    public string Title => loc["Tre.Tab.CashBox"];
    public ObservableCollection<MovementRow> Movements { get; } = [];
    public ObservableCollection<CashBoxChoice> Boxes { get; } = [];

    [ObservableProperty] public partial CashBoxChoice? SelectedBox { get; set; }
    [ObservableProperty] public partial string? BalanceText { get; set; }
    [ObservableProperty] public partial string? Search { get; set; }
    [ObservableProperty] public partial DateTime? FromDate { get; set; }
    [ObservableProperty] public partial DateTime? ToDate { get; set; }

    private bool _choosing;

    public Task LoadAsync() => RefreshAsync();

    partial void OnSelectedBoxChanged(CashBoxChoice? value)
    {
        if (!_choosing && value is not null) _ = RefreshAsync();
    }

    [RelayCommand]
    private Task RefreshAsync() => RunAsync(async () =>
    {
        var boxes = await api.GetCashBoxesAsync();
        var chosen = SelectedBox?.Id ?? (boxes.Count > 0 ? boxes[0].Id : null);
        _choosing = true;
        try
        {
            Boxes.Clear();
            foreach (var b in boxes)
                Boxes.Add(new CashBoxChoice(b.Id, $"{b.Name}  —  {Numbers.Money(b.Balance)} {TreasuryTexts.Currency(b.Currency)}"));
            SelectedBox = Boxes.FirstOrDefault(b => b.Id == chosen);
        }
        finally { _choosing = false; }
        BalanceText = string.Join("     ", boxes.Select(b =>
            string.Format(CultureInfo.CurrentCulture, loc["Tre.CashBalance"], b.Name, Numbers.Money(b.Balance), TreasuryTexts.Currency(b.Currency))));
        if (SelectedBox is null) { Movements.Clear(); return; }
        var page = await api.GetCashBoxMovementsAsync(SelectedBox.Id, new TreasuryMovementQuery
        {
            Search = Search, From = InvTexts.ToDate(FromDate), To = InvTexts.ToDate(ToDate), PageSize = 500,
        });
        Movements.Clear();
        foreach (var m in page.Items) Movements.Add(TreasuryTexts.Row(m, loc));
    }, loc);
}

/// <summary>Company bank accounts: list, add / edit (currency and opening balance fixed once money moved), movements.</summary>
public sealed partial class BankAccountsViewModel(TreasuryApi api, LocalizationService loc, AuthSession session) : ViewModelBase, ITreasuryTab
{
    private int _version;

    public string Title => loc["Tre.Tab.Accounts"];
    public bool CanManage => session.Has(Permissions.Treasury.Manage);
    public IReadOnlyList<CurrencyDto> Currencies { get; } = [CurrencyDto.Sdg, CurrencyDto.Usd];

    public ObservableCollection<BankAccountDto> Accounts { get; } = [];
    public ObservableCollection<MovementRow> Movements { get; } = [];

    [ObservableProperty] public partial BankAccountDto? Selected { get; set; }
    [ObservableProperty] public partial bool IncludeInactive { get; set; }
    [ObservableProperty] public partial bool HasAccount { get; set; }
    [ObservableProperty] public partial long? EditId { get; set; }
    [ObservableProperty] public partial string? BankName { get; set; }
    [ObservableProperty] public partial string? AccountHolder { get; set; }
    [ObservableProperty] public partial string? AccountNumber { get; set; }
    [ObservableProperty] public partial string? Branch { get; set; }
    [ObservableProperty] public partial CurrencyDto Currency { get; set; } = CurrencyDto.Sdg;
    [ObservableProperty] public partial string? OpeningBalanceText { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; } = true;
    [ObservableProperty] public partial string? Notes { get; set; }
    [ObservableProperty] public partial bool IsLocked { get; set; }
    [ObservableProperty] public partial string? StatusMessage { get; set; }

    /// <summary>Currency and opening balance can change only before money moved.</summary>
    public bool CanEditMoney => CanManage && !IsLocked;

    partial void OnIsLockedChanged(bool value) => OnPropertyChanged(nameof(CanEditMoney));
    partial void OnIncludeInactiveChanged(bool value) => _ = LoadAsync();

    public Task LoadAsync() => RunAsync(ReloadAsync, loc);

    partial void OnSelectedChanged(BankAccountDto? value)
    {
        if (value is null) return;
        EditId = value.Id;
        _version = value.Version;
        BankName = value.BankName;
        AccountHolder = value.AccountHolder;
        AccountNumber = value.AccountNumber;
        Branch = value.Branch;
        Currency = value.Currency;
        OpeningBalanceText = Numbers.Money(value.OpeningBalance);
        IsActive = value.IsActive;
        Notes = value.Notes;
        IsLocked = value.HasMovements;
        HasAccount = true;
        StatusMessage = null;
        _ = RunAsync(async () =>
        {
            var page = await api.GetBankAccountMovementsAsync(value.Id, new TreasuryMovementQuery { PageSize = 500 });
            Movements.Clear();
            foreach (var m in page.Items) Movements.Add(TreasuryTexts.Row(m, loc));
        }, loc);
    }

    [RelayCommand]
    private void New()
    {
        Selected = null;
        EditId = null;
        _version = 0;
        BankName = AccountHolder = AccountNumber = Branch = Notes = null;
        Currency = CurrencyDto.Sdg;
        OpeningBalanceText = "0";
        IsActive = true;
        IsLocked = false;
        HasAccount = true;
        Movements.Clear();
        StatusMessage = ErrorMessage = null;
    }

    [RelayCommand]
    private Task SaveAsync() => RunAsync(async () =>
    {
        StatusMessage = null;
        if (!Numbers.TryParseDecimal(OpeningBalanceText, out var opening)) opening = -1;
        var saved = await api.SaveBankAccountAsync(EditId, new SaveBankAccountRequest(BankName ?? "", AccountHolder ?? "", AccountNumber ?? "", Branch,
            Currency, opening, IsActive, Notes, _version));
        await ReloadAsync();
        Selected = Accounts.FirstOrDefault(a => a.Id == saved.Id);
        StatusMessage = loc["Tre.Saved"];
    }, loc);

    private async Task ReloadAsync()
    {
        var keep = Selected?.Id;
        Accounts.Clear();
        foreach (var a in await api.GetBankAccountsAsync(IncludeInactive)) Accounts.Add(a);
        if (keep is not null) Selected = Accounts.FirstOrDefault(a => a.Id == keep);
    }
}

/// <summary>The customers' banks (for cheques).</summary>
public sealed partial class BanksViewModel(TreasuryApi api, LocalizationService loc, AuthSession session) : ViewModelBase, ITreasuryTab
{
    private int _version;

    public string Title => loc["Tre.Tab.Banks"];
    public bool CanManage => session.Has(Permissions.Treasury.BanksManage);
    public ObservableCollection<BankDto> Banks { get; } = [];

    [ObservableProperty] public partial BankDto? Selected { get; set; }
    [ObservableProperty] public partial bool HasBank { get; set; }
    [ObservableProperty] public partial long? EditId { get; set; }
    [ObservableProperty] public partial string? NameAr { get; set; }
    [ObservableProperty] public partial string? NameEn { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; } = true;
    [ObservableProperty] public partial string? StatusMessage { get; set; }

    public Task LoadAsync() => RunAsync(ReloadAsync, loc);

    partial void OnSelectedChanged(BankDto? value)
    {
        if (value is null) return;
        EditId = value.Id;
        _version = value.Version;
        NameAr = value.NameAr;
        NameEn = value.NameEn;
        IsActive = value.IsActive;
        HasBank = true;
        StatusMessage = null;
    }

    [RelayCommand]
    private void New()
    {
        Selected = null;
        EditId = null;
        _version = 0;
        NameAr = NameEn = null;
        IsActive = true;
        HasBank = true;
        StatusMessage = ErrorMessage = null;
    }

    [RelayCommand]
    private Task SaveAsync() => RunAsync(async () =>
    {
        var saved = await api.SaveBankAsync(EditId, new SaveBankRequest(NameAr ?? "", NameEn, IsActive, _version));
        await ReloadAsync();
        Selected = Banks.FirstOrDefault(b => b.Id == saved.Id);
        StatusMessage = loc["Tre.Saved"];
    }, loc);

    private async Task ReloadAsync()
    {
        Banks.Clear();
        foreach (var b in await api.GetBanksAsync(includeInactive: true)) Banks.Add(b);
    }
}

public sealed record StatusOption(ChequeStatusDto? Value, string Text);

/// <summary>Incoming cheques (recorded by POS as Pending; clearing / bouncing comes with the full treasury step).</summary>
public sealed partial class ChequesViewModel(TreasuryApi api, LocalizationService loc, InvoicePrinter printer, AuthSession session, Dialogs dialogs)
    : ViewModelBase, ITreasuryTab
{
    private IReadOnlyList<BankAccountDto> _accounts = [];

    /// <summary>Clear / bounce customers' cheques (plan 11 §5b).</summary>
    public bool CanManage => session.Has(Permissions.Treasury.IncomingChequesManage);
    public bool CanChooseAccount => session.Has(Permissions.Treasury.View);
    /// <summary>Accounts of the selected cheque's currency (a cheque is deposited in its own currency).</summary>
    public IReadOnlyList<BankAccountDto> DepositAccounts => Selected is { } c ? [.. _accounts.Where(a => a.Currency == c.Currency && a.IsActive)] : [];
    public bool IsPendingSelected => Selected?.Status == ChequeStatusDto.Pending;

    [ObservableProperty] public partial BankAccountDto? DepositAccount { get; set; }
    [ObservableProperty] public partial string? BounceReason { get; set; }
    [ObservableProperty] public partial string? StatusMessage { get; set; }

    partial void OnSelectedChanged(IncomingChequeDto? value)
    {
        OnPropertyChanged(nameof(DepositAccounts));
        OnPropertyChanged(nameof(IsPendingSelected));
        DepositAccount = value?.DepositBankAccountId is { } id ? _accounts.FirstOrDefault(a => a.Id == id) : DepositAccounts.FirstOrDefault();
    }

    [RelayCommand]
    private Task ClearChequeAsync()
    {
        if (Selected is not { Status: ChequeStatusDto.Pending } c) return Task.CompletedTask;
        if (!dialogs.Confirm(string.Format(CultureInfo.CurrentCulture, loc["Tre.ConfirmClearIn"], c.ChequeNo, Numbers.Money(c.Amount),
                TreasuryTexts.Currency(c.Currency), DepositAccount?.Display ?? c.DepositAccount ?? "-")))
            return Task.CompletedTask;
        var accountId = DepositAccount?.Id;
        return RunAsync(async () =>
        {
            if (await VoucherPrinter.WithConfirmationAsync(confirmed => api.ClearChequeAsync(c.Id, new ClearChequeRequest(accountId, confirmed, c.Version)),
                    dialogs, loc))
            {
                StatusMessage = string.Format(CultureInfo.CurrentCulture, loc["Tre.ChequeCleared"], c.ChequeNo);
                await FindCoreAsync();
            }
        }, loc);
    }

    [RelayCommand]
    private Task BounceChequeAsync()
    {
        if (Selected is not { Status: ChequeStatusDto.Pending } c) return Task.CompletedTask;
        if (string.IsNullOrWhiteSpace(BounceReason))
        {
            ErrorMessage = loc["Tre.BounceReasonNeeded"];
            return Task.CompletedTask;
        }
        if (!dialogs.Confirm(string.Format(CultureInfo.CurrentCulture, loc["Tre.ConfirmBounceIn"], c.ChequeNo, Numbers.Money(c.Amount),
                TreasuryTexts.Currency(c.Currency), c.CustomerName)))
            return Task.CompletedTask;
        var reason = BounceReason.Trim();
        return RunAsync(async () =>
        {
            await api.BounceChequeAsync(c.Id, new BounceChequeRequest(reason, c.Version));
            BounceReason = null;
            StatusMessage = string.Format(CultureInfo.CurrentCulture, loc["Tre.ChequeBounced"], c.ChequeNo);
            await FindCoreAsync();
        }, loc);
    }

    public string Title => loc["Tre.Tab.Cheques"];
    public ObservableCollection<IncomingChequeDto> Cheques { get; } = [];
    public ObservableCollection<BankDto> Banks { get; } = [];
    public IReadOnlyList<StatusOption> Statuses { get; } =
    [
        new(null, loc["Tre.AllStatuses"]),
        new(ChequeStatusDto.Pending, loc["Pos.ChequeStatus.Pending"]),
        new(ChequeStatusDto.Cleared, loc["Pos.ChequeStatus.Cleared"]),
        new(ChequeStatusDto.Bounced, loc["Pos.ChequeStatus.Bounced"]),
    ];

    [ObservableProperty] public partial string? Search { get; set; }
    [ObservableProperty] public partial StatusOption? Status { get; set; }
    [ObservableProperty] public partial BankDto? Bank { get; set; }
    [ObservableProperty] public partial DateTime? FromDate { get; set; }
    [ObservableProperty] public partial DateTime? ToDate { get; set; }
    [ObservableProperty] public partial IncomingChequeDto? Selected { get; set; }
    [ObservableProperty] public partial string? Summary { get; set; }

    public Task LoadAsync() => RunAsync(async () =>
    {
        Banks.Clear();
        foreach (var b in await api.GetBanksAsync(includeInactive: true)) Banks.Add(b);
        if (CanChooseAccount && CanManage) _accounts = await api.GetBankAccountsAsync(includeInactive: false);
        await FindCoreAsync();
    }, loc);

    [RelayCommand]
    private Task FindAsync() => RunAsync(FindCoreAsync, loc);

    [RelayCommand]
    private void ClearFilters()
    {
        Search = null;
        Status = Statuses[0];
        Bank = null;
        FromDate = ToDate = null;
        _ = FindAsync();
    }

    [RelayCommand]
    private Task OpenInvoiceAsync() => Selected?.InvoiceId is { } id ? printer.ShowInvoiceAsync(id) : Task.CompletedTask;

    private async Task FindCoreAsync()
    {
        var page = await api.GetChequesAsync(new ChequeQuery
        {
            Search = Search, Status = Status?.Value, BankId = Bank?.Id, From = InvTexts.ToDate(FromDate), To = InvTexts.ToDate(ToDate), PageSize = 500,
        });
        Cheques.Clear();
        foreach (var c in page.Items) Cheques.Add(c);
        Summary = string.Format(CultureInfo.CurrentCulture, loc["Tre.ChequesSummary"], page.TotalCount, Numbers.Money(page.Items.Sum(c => c.AmountSdg)));
    }
}

/// <summary>Our cheques to suppliers (plan 11 A8): they leave the bank when they clear; a bounced cheque puts the debt back.</summary>
public sealed partial class OutgoingChequesViewModel(SuppliersApi api, LocalizationService loc, AuthSession session, Dialogs dialogs)
    : ViewModelBase, ITreasuryTab
{
    public string Title => loc["Tre.Tab.OutCheques"];
    public bool CanManage => session.Has(Permissions.Treasury.OutgoingChequesManage);
    public ObservableCollection<OutgoingChequeDto> Cheques { get; } = [];
    public IReadOnlyList<StatusOption> Statuses { get; } =
    [
        new(null, loc["Tre.AllStatuses"]),
        new(ChequeStatusDto.Pending, loc["Pos.ChequeStatus.Pending"]),
        new(ChequeStatusDto.Cleared, loc["Pos.ChequeStatus.Cleared"]),
        new(ChequeStatusDto.Bounced, loc["Pos.ChequeStatus.Bounced"]),
    ];

    [ObservableProperty] public partial string? Search { get; set; }
    [ObservableProperty] public partial StatusOption? Status { get; set; }
    [ObservableProperty] public partial DateTime? FromDate { get; set; }
    [ObservableProperty] public partial DateTime? ToDate { get; set; }
    [ObservableProperty] public partial OutgoingChequeDto? Selected { get; set; }
    [ObservableProperty] public partial string? Summary { get; set; }
    [ObservableProperty] public partial string? BounceReason { get; set; }
    [ObservableProperty] public partial string? StatusMessage { get; set; }

    public bool IsPendingSelected => Selected?.Status == ChequeStatusDto.Pending;

    partial void OnSelectedChanged(OutgoingChequeDto? value) => OnPropertyChanged(nameof(IsPendingSelected));

    public Task LoadAsync() => FindAsync();

    [RelayCommand]
    private Task FindAsync() => RunAsync(FindCoreAsync, loc);

    [RelayCommand]
    private void ClearFilters()
    {
        Search = null;
        Status = Statuses[0];
        FromDate = ToDate = null;
        _ = FindAsync();
    }

    private async Task FindCoreAsync()
    {
        var page = await api.GetChequesAsync(new OutgoingChequeQuery
        {
            Search = Search, Status = Status?.Value, From = InvTexts.ToDate(FromDate), To = InvTexts.ToDate(ToDate), PageSize = 500,
        });
        Cheques.Clear();
        foreach (var c in page.Items) Cheques.Add(c);
        Summary = string.Format(CultureInfo.CurrentCulture, loc["Tre.OutChequesSummary"], page.TotalCount, Numbers.Money(page.Items.Sum(c => c.AmountSdg)),
            Numbers.Money(page.Items.Where(c => c.Status == ChequeStatusDto.Pending).Sum(c => c.AmountSdg)));
    }

    [RelayCommand]
    private Task ClearChequeAsync()
    {
        if (Selected is not { Status: ChequeStatusDto.Pending } c) return Task.CompletedTask;
        if (!dialogs.Confirm(string.Format(CultureInfo.CurrentCulture, loc["Tre.ConfirmClearOut"], c.ChequeNo, Numbers.Money(c.Amount),
                TreasuryTexts.Currency(c.Currency), c.Account)))
            return Task.CompletedTask;
        return RunAsync(async () =>
        {
            if (await VoucherPrinter.WithConfirmationAsync(confirmed => api.ClearChequeAsync(c.Id, new ClearChequeRequest(null, confirmed, c.Version)),
                    dialogs, loc))
            {
                StatusMessage = string.Format(CultureInfo.CurrentCulture, loc["Tre.ChequeCleared"], c.ChequeNo);
                await FindCoreAsync();
            }
        }, loc);
    }

    [RelayCommand]
    private Task BounceChequeAsync()
    {
        if (Selected is not { Status: ChequeStatusDto.Pending } c) return Task.CompletedTask;
        if (string.IsNullOrWhiteSpace(BounceReason))
        {
            ErrorMessage = loc["Tre.BounceReasonNeeded"];
            return Task.CompletedTask;
        }
        if (!dialogs.Confirm(string.Format(CultureInfo.CurrentCulture, loc["Tre.ConfirmBounceOut"], c.ChequeNo, Numbers.Money(c.Amount),
                TreasuryTexts.Currency(c.Currency), c.SupplierName)))
            return Task.CompletedTask;
        var reason = BounceReason.Trim();
        return RunAsync(async () =>
        {
            await api.BounceChequeAsync(c.Id, new BounceChequeRequest(reason, c.Version));
            BounceReason = null;
            StatusMessage = string.Format(CultureInfo.CurrentCulture, loc["Tre.ChequeBounced"], c.ChequeNo);
            await FindCoreAsync();
        }, loc);
    }
}
