using System.Windows;

namespace MedicalTrading.Desktop.Core;

/// <summary>Message boxes that follow the current language direction.</summary>
public sealed class Dialogs(LocalizationService loc)
{
    private MessageBoxOptions Options => loc.IsRightToLeft ? MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign : MessageBoxOptions.None;

    public void Error(string message) =>
        MessageBox.Show(message, loc["Common.Error"], MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK, Options);

    public void Info(string message) =>
        MessageBox.Show(message, loc["App.Title"], MessageBoxButton.OK, MessageBoxImage.Information, MessageBoxResult.OK, Options);

    public bool Confirm(string message) =>
        MessageBox.Show(message, loc["App.Title"], MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No, Options)
            == MessageBoxResult.Yes;

    /// <returns>The chosen file, or null if the user cancelled.</returns>
    public string? OpenFile(string filter)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = filter, CheckFileExists = true };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    /// <returns>The chosen folder, or null if the user cancelled.</returns>
    public string? PickFolder(string? initialFolder)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Multiselect = false };
        if (!string.IsNullOrWhiteSpace(initialFolder) && System.IO.Directory.Exists(initialFolder))
            dialog.InitialDirectory = initialFolder;
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    /// <returns>The chosen path, or null if the user cancelled.</returns>
    public string? SaveFile(string filter, string suggestedName)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = filter, FileName = suggestedName, AddExtension = true, OverwritePrompt = true };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}
