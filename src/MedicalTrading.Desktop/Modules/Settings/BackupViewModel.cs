using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.ApiClient.Http;
using MedicalTrading.Contracts.Backup;
using MedicalTrading.Desktop.Core;
using Microsoft.Extensions.DependencyInjection;

namespace MedicalTrading.Desktop.Modules.Settings;

/// <summary>Texts shared by the Backup tab and the start-up warning.</summary>
public static class BackupTexts
{
    public static string When(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public static string Size(long? bytes) => bytes switch
    {
        null => "",
        < 1024 * 1024 => (bytes.Value / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " KB",
        _ => (bytes.Value / 1024.0 / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " MB",
    };

    /// <summary>Why the administrator's attention is needed (plan 01 §8), or null when all is well.</summary>
    public static string? Problem(BackupStatusDto status, LocalizationService loc)
    {
        if (status.StopReason != BackupStopReason.None)
            return string.Format(CultureInfo.CurrentCulture, loc["Backup.Problem.Stopped"], loc[$"Backup.Stop.{status.StopReason}"], status.Folder);
        if (status.LastBackup is { Succeeded: false } failed)
            return string.Format(CultureInfo.CurrentCulture, loc["Backup.Problem.LastFailed"], When(failed.AtUtc), failed.Error);
        if (status.LastSuccessfulBackup is null)
            return loc["Backup.Problem.NeverSucceeded"];
        if (status.NeedsAttention)
            return string.Format(CultureInfo.CurrentCulture, loc["Backup.Problem.TooOld"], When(status.LastSuccessfulBackup.AtUtc));
        return null;
    }
}

/// <summary>One line of the backup log, ready for display.</summary>
public sealed record BackupLogRow(string When, string Type, bool Succeeded, string? File, string Size, string? Duration, string? User, string? Details);

/// <summary>
/// Backup tab (plan 01 §8): status, folder / daily time / retention, Backup Now, Restore and the log.
/// Changes work only on the Main Computer; elsewhere the tab is read-only.
/// </summary>
public sealed partial class BackupViewModel(
    BackupApi api,
    LocalizationService loc,
    Dialogs dialogs,
    SessionNotice notice,
    IServiceProvider services) : ViewModelBase, ISettingsTab
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    private bool _polling;

    public string Title => loc["Settings.Tab.Backup"];

    public ObservableCollection<BackupLogRow> Log { get; } = [];

    [ObservableProperty]
    public partial bool CanManage { get; set; }

    [ObservableProperty]
    public partial string? ServerMachine { get; set; }

    [ObservableProperty]
    public partial bool IsAutomationRunning { get; set; }

    [ObservableProperty]
    public partial string? StateText { get; set; }

    [ObservableProperty]
    public partial string? ProblemText { get; set; }

    [ObservableProperty]
    public partial string? NextRunText { get; set; }

    [ObservableProperty]
    public partial string? LastBackupText { get; set; }

    [ObservableProperty]
    public partial string? Folder { get; set; }

    [ObservableProperty]
    public partial string DailyTimeText { get; set; } = "20:00";

    [ObservableProperty]
    public partial string KeepDaysText { get; set; } = "1";

    /// <summary>The running operation and its stage, e.g. "Restore: checking the backup file...".</summary>
    [ObservableProperty]
    public partial string? OperationText { get; set; }

    [ObservableProperty]
    public partial string? StatusMessage { get; set; }

    public Task LoadAsync() => RunAsync(RefreshCoreAsync, loc);

    [RelayCommand]
    private Task RefreshAsync() => RunAsync(RefreshCoreAsync, loc);

    [RelayCommand]
    private void ChangeFolder()
    {
        if (dialogs.PickFolder(Folder) is { } folder)
            Folder = folder;
    }

    [RelayCommand]
    private Task SaveSettingsAsync()
    {
        StatusMessage = null;
        if (!TimeOnly.TryParseExact(DailyTimeText?.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
        {
            ErrorMessage = loc["Backup.InvalidTime"];
            return Task.CompletedTask;
        }
        if (!int.TryParse(KeepDaysText?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var keepDays) || keepDays is < 1 or > 365)
        {
            ErrorMessage = loc["Backup.InvalidKeepDays"];
            return Task.CompletedTask;
        }
        if (string.IsNullOrWhiteSpace(Folder))
        {
            ErrorMessage = loc["Backup.ChooseFolder"];
            return Task.CompletedTask;
        }

        return RunAsync(async () =>
        {
            Apply(await api.UpdateSettingsAsync(new UpdateBackupSettingsRequest(Folder, time, keepDays)));
            await LoadLogAsync();
            StatusMessage = loc["Backup.SettingsSaved"];
            StartPollingIfRunning(await api.GetStatusAsync());
        }, loc);
    }

    [RelayCommand]
    private Task BackupNowAsync() => RunAsync(async () =>
    {
        StatusMessage = null;
        var op = await api.RunNowAsync();
        OperationText = OperationLine(op);
        _ = PollAsync(op.Id);
    }, loc);

    [RelayCommand]
    private async Task RestoreAsync()
    {
        StatusMessage = null;
        ErrorMessage = null;
        var window = services.GetRequiredService<RestoreWindow>();
        window.Owner = System.Windows.Application.Current.MainWindow;
        if (window.ShowDialog() != true || window.ViewModel.StartedOperation is not { } op)
            return;

        // A successful restore ends every session, ours included: the sign-in screen then shows this message.
        notice.Set(loc["Backup.RestoreSignInAgain"]);
        OperationText = OperationLine(op);
        await PollAsync(op.Id);
    }

    private async Task RefreshCoreAsync()
    {
        var status = await api.GetStatusAsync();
        Apply(status);
        Folder = status.Folder;
        DailyTimeText = status.DailyTime.ToString("HH:mm", CultureInfo.InvariantCulture);
        KeepDaysText = status.KeepDays.ToString(CultureInfo.InvariantCulture);
        await LoadLogAsync();
        StartPollingIfRunning(status);
    }

    private void StartPollingIfRunning(BackupStatusDto status)
    {
        if (status.CurrentOperation is { } op)
            _ = PollAsync(op.Id);
    }

    /// <summary>Follows a running backup or restore until it ends, then shows its result.</summary>
    private async Task PollAsync(Guid operationId)
    {
        if (_polling) return;
        _polling = true;
        try
        {
            while (true)
            {
                await Task.Delay(PollInterval);
                var status = await api.GetStatusAsync();
                Apply(status);
                if (status.CurrentOperation is { } running)
                {
                    OperationText = OperationLine(running);
                    continue;
                }

                OperationText = null;
                var log = await LoadLogAsync();
                var result = log.FirstOrDefault(e => e.OperationId == operationId
                    && e.Type is BackupLogType.Manual or BackupLogType.Automatic or BackupLogType.Restore);
                notice.Set(null); // the session is still valid: the restore did not complete (or it was a backup)
                if (result is { Succeeded: true })
                    StatusMessage = string.Format(CultureInfo.CurrentCulture, loc["Backup.Done"], loc[$"Backup.Type.{result.Type}"], result.FileName);
                else if (result is not null)
                    ErrorMessage = result.Error;
                return;
            }
        }
        catch (ApiConnectionException)
        {
            ErrorMessage = loc["Backup.LostContact"];
        }
        catch (ApiException ex) when (ex.IsUnauthorized)
        {
            // The restore succeeded and ended every session: the app returns to the sign-in screen.
        }
        catch (ApiException ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            _polling = false;
        }
    }

    private void Apply(BackupStatusDto status)
    {
        CanManage = status.CanManageFromThisComputer;
        ServerMachine = status.ServerMachineName;
        IsAutomationRunning = status.IsAutomationRunning;
        StateText = status.IsAutomationRunning
            ? loc["Backup.State.Running"]
            : string.Format(CultureInfo.CurrentCulture, loc["Backup.State.Stopped"], loc[$"Backup.Stop.{status.StopReason}"]);
        ProblemText = BackupTexts.Problem(status, loc);
        NextRunText = status.NextRunUtc is { } next ? BackupTexts.When(next) : "-";
        LastBackupText = status.LastBackup is { } last
            ? $"{BackupTexts.When(last.AtUtc)}  ·  {(last.Succeeded ? loc["Backup.Result.Ok"] : loc["Backup.Result.Failed"])}  ·  {last.FileName}"
            : loc["Backup.None"];
    }

    private async Task<IReadOnlyList<BackupLogEntryDto>> LoadLogAsync()
    {
        var entries = await api.GetLogAsync(100);
        Log.Clear();
        foreach (var e in entries)
        {
            var details = e.Type == BackupLogType.SettingsChanged
                ? $"{loc[$"Backup.Setting.{e.Setting}"]}: {e.OldValue ?? "-"} → {e.NewValue}"
                : e.Error;
            Log.Add(new BackupLogRow(BackupTexts.When(e.AtUtc), loc[$"Backup.Type.{e.Type}"], e.Succeeded, e.FileName,
                BackupTexts.Size(e.SizeBytes), e.DurationSeconds is { } s ? s.ToString("0.#", CultureInfo.InvariantCulture) + " s" : null,
                e.UserName, details));
        }
        return entries;
    }

    private string OperationLine(BackupOperationDto op) =>
        $"{loc[$"Backup.Kind.{op.Kind}"]}: {loc[$"Backup.Stage.{op.Stage}"]}";
}
