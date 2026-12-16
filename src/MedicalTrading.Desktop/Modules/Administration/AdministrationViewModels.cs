using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MedicalTrading.ApiClient;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.Contracts.Administration;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Desktop.Core;
using MedicalTrading.Desktop.Modules.Inventory;
using MedicalTrading.Reporting.Excel;

namespace MedicalTrading.Desktop.Modules.Administration;

/// <summary>A tab of the Users &amp; Permissions page; loaded the first time it is opened.</summary>
public interface IAdminTab
{
    string Title { get; }
    Task LoadAsync();
}

/// <summary>Users &amp; Permissions (plan 08 §6): Users, Roles and Audit log tabs, each shown only with its permission.</summary>
public sealed partial class AdministrationPageViewModel : ObservableObject
{
    private readonly HashSet<IAdminTab> _loaded = [];

    public AdministrationPageViewModel(AuthSession session, UsersViewModel users, RolesViewModel roles, AuditViewModel audit)
    {
        var tabs = new List<IAdminTab>();
        if (session.Has(Permissions.Users.View)) tabs.Add(users);
        if (session.Has(Permissions.Roles.View)) tabs.Add(roles);
        if (session.Has(Permissions.Audit.View)) tabs.Add(audit);
        Tabs = tabs;
        SelectedTab = tabs.FirstOrDefault();
    }

    public static bool IsAvailableTo(AuthSession session) =>
        session.Has(Permissions.Users.View) || session.Has(Permissions.Roles.View) || session.Has(Permissions.Audit.View);

    public IReadOnlyList<IAdminTab> Tabs { get; }

    [ObservableProperty]
    public partial IAdminTab? SelectedTab { get; set; }

    partial void OnSelectedTabChanged(IAdminTab? value)
    {
        if (value is not null && _loaded.Add(value)) _ = value.LoadAsync();
    }
}

public sealed partial class RoleChoice : ObservableObject
{
    public long Id { get; init; }
    public required string Name { get; init; }
    public string? Description { get; init; }

    [ObservableProperty] public partial bool IsChecked { get; set; }
}

/// <summary>Users tab (plan 08 §4): list, editor with roles, set password, unlock, activate / deactivate.</summary>
public sealed partial class UsersViewModel(AdministrationApi api, AuthSession session, LocalizationService loc, Dialogs dialogs)
    : ViewModelBase, IAdminTab
{
    private int _version;
    private bool _wasActive;

    public string Title => loc["Admin.Tab.Users"];
    public bool CanManage => session.Has(Permissions.Users.Manage);

    public ObservableCollection<UserListItemDto> Users { get; } = [];
    public ObservableCollection<RoleChoice> Roles { get; } = [];

    [ObservableProperty] public partial string? Search { get; set; }
    [ObservableProperty] public partial bool IncludeInactive { get; set; } = true;
    [ObservableProperty] public partial UserListItemDto? Selected { get; set; }

    [ObservableProperty] public partial bool HasUser { get; set; }
    [ObservableProperty] public partial long? EditId { get; set; }
    [ObservableProperty] public partial string? UserName { get; set; }
    [ObservableProperty] public partial string? FullName { get; set; }
    [ObservableProperty] public partial string? Phone { get; set; }
    [ObservableProperty] public partial string? Notes { get; set; }
    [ObservableProperty] public partial bool IsActive { get; set; } = true;
    [ObservableProperty] public partial bool IsLockedOut { get; set; }
    [ObservableProperty] public partial string? LastLoginText { get; set; }
    [ObservableProperty] public partial bool MustChangePassword { get; set; }
    [ObservableProperty] public partial string? StatusMessage { get; set; }

    /// <summary>Set by the view from its password boxes (never bound, never stored).</summary>
    public string Password { private get; set; } = "";
    public string PasswordConfirm { private get; set; } = "";

    public bool IsNew => EditId is null;

    partial void OnEditIdChanged(long? value) => OnPropertyChanged(nameof(IsNew));

    public event EventHandler? ClearPasswordsRequested;

    public Task LoadAsync() => RunAsync(async () =>
    {
        await LoadRolesAsync();
        await LoadUsersAsync();
    }, loc);

    [RelayCommand]
    private Task FindAsync() => RunAsync(LoadUsersAsync, loc);

    partial void OnSelectedChanged(UserListItemDto? value)
    {
        if (value is not null) _ = RunAsync(() => ShowAsync(value.Id), loc);
    }

    [RelayCommand]
    private void New()
    {
        Selected = null;
        EditId = null;
        _version = 0;
        UserName = FullName = Phone = Notes = LastLoginText = null;
        IsActive = true;
        IsLockedOut = false;
        MustChangePassword = false;
        foreach (var r in Roles) r.IsChecked = false;
        ClearPasswordsRequested?.Invoke(this, EventArgs.Empty);
        StatusMessage = ErrorMessage = null;
        HasUser = true;
    }

    [RelayCommand]
    private Task SaveAsync()
    {
        StatusMessage = null;
        var roleIds = Roles.Where(r => r.IsChecked).Select(r => r.Id).ToList();
        if (IsNew && Password != PasswordConfirm)
        {
            ErrorMessage = loc["Password.Mismatch"];
            return Task.CompletedTask;
        }
        if (!IsNew && _wasActive && !IsActive
            && !dialogs.Confirm(string.Format(CultureInfo.CurrentCulture, loc["Admin.ConfirmDeactivate"], FullName)))
            return Task.CompletedTask;
        return RunAsync(async () =>
        {
            var saved = IsNew
                ? await api.CreateUserAsync(new CreateUserRequest(UserName ?? "", FullName ?? "", Phone, Notes, roleIds, Password, MustChangePassword))
                : await api.UpdateUserAsync(EditId!.Value, new UpdateUserRequest(FullName ?? "", Phone, Notes, roleIds, IsActive, _version));
            ClearPasswordsRequested?.Invoke(this, EventArgs.Empty);
            await LoadUsersAsync();
            await ShowAsync(saved.Id);
            StatusMessage = string.Format(CultureInfo.CurrentCulture, loc["Admin.UserSaved"], saved.UserName);
        }, loc);
    }

    [RelayCommand]
    private Task SetPasswordAsync()
    {
        StatusMessage = null;
        if (EditId is not { } id) return Task.CompletedTask;
        if (Password != PasswordConfirm)
        {
            ErrorMessage = loc["Password.Mismatch"];
            return Task.CompletedTask;
        }
        return RunAsync(async () =>
        {
            await api.SetPasswordAsync(id, new SetPasswordRequest(Password, MustChangePassword));
            ClearPasswordsRequested?.Invoke(this, EventArgs.Empty);
            await ShowAsync(id);
            StatusMessage = loc["Admin.PasswordSet"];
        }, loc);
    }

    [RelayCommand]
    private Task UnlockAsync() => EditId is not { } id ? Task.CompletedTask : RunAsync(async () =>
    {
        await api.UnlockAsync(id);
        await LoadUsersAsync();
        await ShowAsync(id);
        StatusMessage = loc["Admin.Unlocked"];
    }, loc);

    private async Task LoadUsersAsync()
    {
        var page = await api.GetUsersAsync(Search, IncludeInactive);
        Users.Clear();
        foreach (var u in page.Items) Users.Add(u);
    }

    private async Task LoadRolesAsync()
    {
        Roles.Clear();
        foreach (var r in await api.GetRoleOptionsAsync()) Roles.Add(new RoleChoice { Id = r.Id, Name = r.Name, Description = r.Description });
    }

    private async Task ShowAsync(long id)
    {
        var u = await api.GetUserAsync(id);
        if (u.RoleIds.Any(r => Roles.All(x => x.Id != r))) await LoadRolesAsync();
        EditId = u.Id;
        _version = u.Version;
        UserName = u.UserName;
        FullName = u.FullName;
        Phone = u.Phone;
        Notes = u.Notes;
        IsActive = u.IsActive;
        _wasActive = u.IsActive;
        IsLockedOut = u.IsLockedOut;
        MustChangePassword = false;
        LastLoginText = u.LastLoginAtUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "-";
        foreach (var r in Roles) r.IsChecked = u.RoleIds.Contains(r.Id);
        HasUser = true;
    }
}

public sealed partial class PermissionItem : ObservableObject
{
    public required string Code { get; init; }
    public required string Text { get; init; }

    [ObservableProperty] public partial bool IsChecked { get; set; }
}

public sealed record PermissionGroupRow(string Title, IReadOnlyList<PermissionItem> Items);

/// <summary>Roles tab (plan 08 §4): permissions as checkboxes grouped by module.</summary>
public sealed partial class RolesViewModel : ViewModelBase, IAdminTab
{
    private readonly AdministrationApi _api;
    private readonly LocalizationService _loc;
    private readonly Dialogs _dialogs;
    private int _version;

    public RolesViewModel(AdministrationApi api, AuthSession session, LocalizationService loc, Dialogs dialogs)
    {
        _api = api;
        _loc = loc;
        _dialogs = dialogs;
        CanManage = session.Has(Permissions.Roles.Manage);
        Groups = [.. Permissions.Groups.Select(g => new PermissionGroupRow(loc[$"PermGroup.{g.Name}"],
            [.. g.Codes.Select(c => new PermissionItem { Code = c, Text = loc[$"Perm.{c}"] })]))];
    }

    public string Title => _loc["Admin.Tab.Roles"];
    public bool CanManage { get; }
    public ObservableCollection<RoleDto> Roles { get; } = [];
    public IReadOnlyList<PermissionGroupRow> Groups { get; }

    [ObservableProperty] public partial RoleDto? Selected { get; set; }
    [ObservableProperty] public partial bool HasRole { get; set; }
    [ObservableProperty] public partial long? EditId { get; set; }
    [ObservableProperty] public partial string? Name { get; set; }
    [ObservableProperty] public partial string? Description { get; set; }
    [ObservableProperty] public partial bool IsSystem { get; set; }
    [ObservableProperty] public partial string? StatusMessage { get; set; }

    /// <summary>Plan 10 P7: the largest invoice discount (%) users of this role may give, with the "give discount" permission.</summary>
    [ObservableProperty] public partial string? MaxDiscountText { get; set; }

    /// <summary>The Administrator role cannot be edited; other roles only with roles.manage.</summary>
    public bool CanEdit => CanManage && !IsSystem;

    partial void OnIsSystemChanged(bool value) => OnPropertyChanged(nameof(CanEdit));

    public Task LoadAsync() => RunAsync(ReloadAsync, _loc);

    partial void OnSelectedChanged(RoleDto? value)
    {
        if (value is null) return;
        EditId = value.Id;
        _version = value.Version;
        Name = value.Name;
        Description = value.Description;
        MaxDiscountText = value.MaxDiscountPercent.ToString("0.##", CultureInfo.InvariantCulture);
        IsSystem = value.IsSystem;
        foreach (var item in Groups.SelectMany(g => g.Items)) item.IsChecked = value.Permissions.Contains(item.Code);
        HasRole = true;
        StatusMessage = null;
    }

    [RelayCommand]
    private void New()
    {
        Selected = null;
        EditId = null;
        _version = 0;
        Name = Description = null;
        MaxDiscountText = "0";
        IsSystem = false;
        foreach (var item in Groups.SelectMany(g => g.Items)) item.IsChecked = false;
        HasRole = true;
        StatusMessage = ErrorMessage = null;
    }

    [RelayCommand]
    private Task SaveAsync() => RunAsync(async () =>
    {
        StatusMessage = null;
        if (!Numbers.TryParseDecimal(MaxDiscountText, out var maxDiscount) || maxDiscount is < 0 or > 100)
        {
            ErrorMessage = _loc["Admin.InvalidMaxDiscount"];
            return;
        }
        var saved = await _api.SaveRoleAsync(EditId, new SaveRoleRequest(Name ?? "", Description,
            [.. Groups.SelectMany(g => g.Items).Where(i => i.IsChecked).Select(i => i.Code)], _version, maxDiscount));
        await ReloadAsync();
        Selected = Roles.FirstOrDefault(r => r.Id == saved.Id);
        StatusMessage = string.Format(CultureInfo.CurrentCulture, _loc["Admin.RoleSaved"], saved.Name);
    }, _loc);

    [RelayCommand]
    private Task DeleteAsync()
    {
        if (EditId is not { } id || !_dialogs.Confirm(string.Format(CultureInfo.CurrentCulture, _loc["Admin.ConfirmDeleteRole"], Name)))
            return Task.CompletedTask;
        return RunAsync(async () =>
        {
            await _api.DeleteRoleAsync(id);
            HasRole = false;
            await ReloadAsync();
            StatusMessage = _loc["Admin.RoleDeleted"];
        }, _loc);
    }

    private async Task ReloadAsync()
    {
        Roles.Clear();
        foreach (var r in await _api.GetRolesAsync()) Roles.Add(r);
    }
}

/// <summary>One audit row, with its changes as readable lines.</summary>
public sealed record AuditRow(long Id, string When, string? User, string Action, string? Type, string? RecordId, string? Machine, string Details);

/// <summary>Audit log tab (plan 08 §5).</summary>
public sealed partial class AuditViewModel : ViewModelBase, IAdminTab
{
    private const int PageSize = 200;
    private readonly AdministrationApi _api;
    private readonly LocalizationService _loc;
    private readonly Dialogs _dialogs;
    private readonly IExcelExporter _excel;
    private int _page;
    private int _total;

    public AuditViewModel(AdministrationApi api, LocalizationService loc, Dialogs dialogs, IExcelExporter excel)
    {
        _api = api;
        _loc = loc;
        _dialogs = dialogs;
        _excel = excel;
        Actions = [new Option<AuditActionDto?>(null, loc["Inv.All"]),
            .. Enum.GetValues<AuditActionDto>().Select(a => new Option<AuditActionDto?>(a, loc[$"Audit.Action.{a}"]))];
        Action = Actions[0];
    }

    public string Title => _loc["Admin.Tab.Audit"];
    public IReadOnlyList<Option<AuditActionDto?>> Actions { get; }
    public ObservableCollection<string> EntityTypes { get; } = [];
    public ObservableCollection<AuditRow> Rows { get; } = [];

    [ObservableProperty] public partial DateTime? FromDate { get; set; } = DateTime.Today;
    [ObservableProperty] public partial DateTime? ToDate { get; set; } = DateTime.Today;
    [ObservableProperty] public partial Option<AuditActionDto?> Action { get; set; }
    [ObservableProperty] public partial string? EntityType { get; set; }
    [ObservableProperty] public partial string? Search { get; set; }
    [ObservableProperty] public partial AuditRow? Selected { get; set; }
    [ObservableProperty] public partial string? TotalText { get; set; }
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(LoadMoreCommand))] public partial bool HasMore { get; set; }

    public Task LoadAsync() => RunAsync(async () =>
    {
        EntityTypes.Clear();
        EntityTypes.Add("");
        foreach (var t in await _api.GetAuditEntityTypesAsync()) EntityTypes.Add(t);
        await QueryAsync(reset: true);
    }, _loc);

    [RelayCommand]
    private Task FindAsync() => RunAsync(() => QueryAsync(reset: true), _loc);

    [RelayCommand(CanExecute = nameof(HasMore))]
    private Task LoadMoreAsync() => RunAsync(() => QueryAsync(reset: false), _loc);

    private async Task QueryAsync(bool reset)
    {
        if (reset) { _page = 0; Rows.Clear(); }
        _page++;
        var result = await _api.SearchAuditAsync(new AuditQuery
        {
            From = InvTexts.ToDate(FromDate), To = InvTexts.ToDate(ToDate), Action = Action.Value,
            EntityType = string.IsNullOrEmpty(EntityType) ? null : EntityType, Search = Search, Page = _page, PageSize = PageSize,
        });
        foreach (var e in result.Items)
            Rows.Add(new AuditRow(e.Id, e.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), e.UserName,
                _loc[$"Audit.Action.{e.Action}"], e.EntityType, e.EntityId, e.ClientMachine, FormatChanges(e.Changes)));
        _total = result.TotalCount;
        HasMore = Rows.Count < _total;
        TotalText = string.Format(CultureInfo.CurrentCulture, _loc["Admin.AuditCount"], Rows.Count, _total);
    }

    [RelayCommand]
    private void Export()
    {
        var path = _dialogs.SaveFile(_loc["Common.ExcelFilter"], $"audit-{DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.xlsx");
        if (path is null) return;
        var bytes = _excel.Export(_loc["Admin.Tab.Audit"],
            [
                new ExcelColumn<AuditRow>(_loc["Inv.Col.When"], r => r.When),
                new ExcelColumn<AuditRow>(_loc["Inv.Col.User"], r => r.User),
                new ExcelColumn<AuditRow>(_loc["Admin.Col.Action"], r => r.Action),
                new ExcelColumn<AuditRow>(_loc["Admin.Col.Record"], r => r.Type),
                new ExcelColumn<AuditRow>(_loc["Admin.Col.RecordId"], r => r.RecordId),
                new ExcelColumn<AuditRow>(_loc["Admin.Col.Machine"], r => r.Machine),
                new ExcelColumn<AuditRow>(_loc["Admin.Col.Details"], r => r.Details),
            ],
            Rows, new ExcelExportOptions { Title = _loc["Admin.Tab.Audit"], Subtitle = TotalText, RightToLeft = _loc.IsRightToLeft });
        try { File.WriteAllBytes(path, bytes); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorMessage = ex.Message; }
    }

    /// <summary>"Field: old → new" per line for updates; "Field: value" otherwise.</summary>
    internal static string FormatChanges(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return "";
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return json;
            var text = new StringBuilder();
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("old", out var o) && p.Value.TryGetProperty("new", out var n))
                    text.Append(p.Name).Append(": ").Append(Value(o)).Append(" → ").Append(Value(n)).AppendLine();
                else
                    text.Append(p.Name).Append(": ").Append(Value(p.Value)).AppendLine();
            }
            return text.ToString().TrimEnd();
        }
        catch (JsonException)
        {
            return json;
        }

        static string Value(JsonElement e) => e.ValueKind switch
        {
            JsonValueKind.Null => "-",
            JsonValueKind.String => e.GetString() ?? "",
            JsonValueKind.Array => string.Join(", ", e.EnumerateArray().Select(Value)),
            _ => e.GetRawText(),
        };
    }
}
