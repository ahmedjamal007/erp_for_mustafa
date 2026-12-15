using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.Contracts.Backup;
using MedicalTrading.Desktop.Core;

namespace MedicalTrading.Desktop.Modules.Settings;

public sealed record BackupFileRow(string FileName, string FullPath, string Modified, string Size, bool IsSafetyBackup);

/// <summary>
/// Restore dialog (plan 01 §7): pick a backup from the folder or browse for one, read the warning, type the
/// confirmation word. The server verifies the file, takes a safety backup and restores.
/// </summary>
public sealed partial class RestoreViewModel(BackupApi api, LocalizationService loc, Dialogs dialogs) : ViewModelBase
{
    public event EventHandler<bool>? Completed;

    public ObservableCollection<BackupFileRow> Files { get; } = [];

    public string ConfirmationWord => loc.IsRightToLeft ? RestoreConfirmation.Arabic : RestoreConfirmation.English;

    /// <summary>Set when the server accepted the restore.</summary>
    public BackupOperationDto? StartedOperation { get; private set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    public partial BackupFileRow? SelectedFile { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    public partial string? SelectedPath { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RestoreCommand))]
    public partial string? Confirmation { get; set; }

    partial void OnSelectedFileChanged(BackupFileRow? value)
    {
        if (value is not null) SelectedPath = value.FullPath;
    }

    public Task LoadAsync() => RunAsync(async () =>
    {
        Files.Clear();
        foreach (var f in await api.GetFilesAsync())
            Files.Add(new BackupFileRow(f.FileName, f.FullPath, BackupTexts.When(f.ModifiedAtUtc), BackupTexts.Size(f.SizeBytes), f.IsSafetyBackup));
        SelectedFile = Files.FirstOrDefault(f => !f.IsSafetyBackup);
    }, loc);

    [RelayCommand]
    private void Browse()
    {
        if (dialogs.OpenFile(loc["Backup.FileFilter"]) is { } path)
        {
            SelectedFile = null;
            SelectedPath = path;
        }
    }

    private bool CanRestore() => !string.IsNullOrWhiteSpace(SelectedPath) && RestoreConfirmation.Matches(Confirmation);

    [RelayCommand(CanExecute = nameof(CanRestore))]
    private Task RestoreAsync() => RunAsync(async () =>
    {
        StartedOperation = await api.RestoreAsync(SelectedPath!, Confirmation!);
        Completed?.Invoke(this, true);
    }, loc);

    [RelayCommand]
    private void Cancel() => Completed?.Invoke(this, false);
}
