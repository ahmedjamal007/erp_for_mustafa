using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.ApiClient.Http;
using MedicalTrading.Contracts.Notifications;
using MedicalTrading.Desktop.Core;

namespace MedicalTrading.Desktop.Shell;

/// <summary>One notification, with its text in the current language.</summary>
public sealed record NotificationRow(
    long Id, NotificationTypeDto Type, NotificationSeverityDto Severity, string Title, string Body, string When,
    bool IsRead, bool IsClosed, string? ClosedText, string? EntityType, long? EntityId)
{
    public bool IsUnread => !IsRead && !IsClosed;
}

/// <summary>Builds notification texts from their type and values (plan 07 §3: the reader's language).</summary>
public static class NotificationTexts
{
    public static NotificationRow ToRow(NotificationDto n, LocalizationService loc)
    {
        string V(string key) => n.Values.TryGetValue(key, out var value) ? value : "";
        string F(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, loc[key], args);

        var (title, body) = n.Type switch
        {
            NotificationTypeDto.AdjustmentPendingApproval => (loc["Notif.Pending.Title"],
                F("Notif.Pending.Body", V("number"), loc[$"Inv.Reason.{V("reason")}"], V("requestedBy"))),
            NotificationTypeDto.AdjustmentDecided => (F("Notif.Decided.Title", V("number"), loc[$"Inv.Status.{V("status")}"]),
                V("note").Length == 0 ? F("Notif.Decided.By", V("decidedBy")) : F("Notif.Decided.ByWithNote", V("decidedBy"), V("note"))),
            NotificationTypeDto.LowStock => (loc["Notif.LowStock.Title"], F("Notif.LowStock.Body", V("count"))),
            NotificationTypeDto.ExpiringStock => (loc["Notif.Expiring.Title"], F("Notif.Expiring.Body", V("expired"), V("soon"), V("days"))),
            NotificationTypeDto.BackupProblem => (loc["Notif.Backup.Title"], V("error")),
            NotificationTypeDto.ExchangeRateNotSet => (loc["Notif.Rate.Title"], F("Notif.Rate.Body", V("date"))),
            NotificationTypeDto.SupplierInvoicesDue => (loc["Notif.SupplierDue.Title"],
                F("Notif.SupplierDue.Body", V("overdue"), V("soon"), V("suppliers"), V("days"))),
            NotificationTypeDto.PendingInvoicesBeforeClosing => (loc["Notif.PendingClosing.Title"], F("Notif.PendingClosing.Body", V("count"))),
            NotificationTypeDto.PendingInvoicesFromYesterday => (loc["Notif.PendingYesterday.Title"],
                F(V("older") == "1" ? "Notif.PendingYesterday.BodyOlder" : "Notif.PendingYesterday.Body", V("count"))),
            _ => (n.Type.ToString(), ""),
        };

        string? closed = !n.IsClosed ? null : n.ClosedNote switch
        {
            "Approved" or "Rejected" => F($"Notif.Closed.{n.ClosedNote}", n.ClosedBy ?? "-"),
            "Deleted" => loc["Notif.Closed.Deleted"],
            _ => loc["Notif.Closed.Done"],
        };

        return new NotificationRow(n.Id, n.Type, n.Severity, title, body,
            n.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            n.IsRead, n.IsClosed, closed, n.EntityType, n.EntityId);
    }
}

/// <summary>The bell in the top bar: unread count, the list, and opening a notification's item (plan 07 §6).</summary>
public sealed partial class NotificationCenterViewModel(NotificationsApi api, LocalizationService loc) : ObservableObject
{
    private long _lastSeenId = -1;

    public ObservableCollection<NotificationRow> Items { get; } = [];

    /// <summary>Raised to open the item a notification is about.</summary>
    public event EventHandler<NotificationRow>? OpenRequested;

    /// <summary>Raised for notifications that arrived since the previous check (for the pop-up).</summary>
    public event EventHandler<IReadOnlyList<NotificationRow>>? Arrived;

    [ObservableProperty] public partial int UnreadCount { get; set; }
    [ObservableProperty] public partial int OpenApprovals { get; set; }
    [ObservableProperty] public partial bool IsOpen { get; set; }

    partial void OnIsOpenChanged(bool value)
    {
        if (value) _ = LoadListAsync();
    }

    /// <summary>Called by the shell's 30-second server check.</summary>
    public async Task CheckAsync(CancellationToken ct)
    {
        var summary = await api.GetSummaryAsync(ct);
        UnreadCount = summary.UnreadCount;
        OpenApprovals = summary.OpenApprovals;
        if (_lastSeenId < 0)
        {
            _lastSeenId = summary.LatestId; // first check after sign-in: the sign-in summary covers what is already there
            return;
        }
        if (summary.LatestId <= _lastSeenId) return;

        var fresh = await api.GetAsync(unreadOnly: true, take: 20, afterId: _lastSeenId, ct);
        _lastSeenId = summary.LatestId;
        if (fresh.Count > 0)
            Arrived?.Invoke(this, [.. fresh.Select(n => NotificationTexts.ToRow(n, loc))]);
        if (IsOpen) await LoadListAsync();
    }

    public async Task<NotificationSummaryDto> GetSummaryAsync() => await api.GetSummaryAsync();

    [RelayCommand]
    private async Task MarkAllReadAsync()
    {
        await Safe(async () =>
        {
            await api.MarkAllReadAsync();
            UnreadCount = 0;
            await LoadListAsync();
        });
    }

    [RelayCommand]
    public async Task OpenAsync(NotificationRow? row)
    {
        if (row is null) return;
        IsOpen = false;
        if (!row.IsRead)
            await Safe(async () =>
            {
                await api.MarkReadAsync(row.Id);
                if (row.IsUnread) UnreadCount = Math.Max(0, UnreadCount - 1);
            });
        OpenRequested?.Invoke(this, row);
    }

    private async Task LoadListAsync() => await Safe(async () =>
    {
        var list = await api.GetAsync(unreadOnly: false, take: 50);
        Items.Clear();
        foreach (var n in list) Items.Add(NotificationTexts.ToRow(n, loc));
    });

    private static async Task Safe(Func<Task> action)
    {
        try { await action(); }
        catch (ApiConnectionException) { /* the status bar shows the connection problem */ }
        catch (ApiException) { /* e.g. the session ended: handled by the app */ }
    }
}
