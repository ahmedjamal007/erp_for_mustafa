using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.Desktop.Core;

namespace MedicalTrading.Desktop.Login;

public sealed partial class ChangePasswordViewModel(AuthApi auth, LocalizationService loc, Dialogs dialogs) : ViewModelBase
{
    public event EventHandler<bool>? Completed;

    /// <summary>First sign-in (or reset by an administrator): cannot be skipped.</summary>
    [ObservableProperty]
    public partial bool IsForced { get; set; }

    public string CurrentPassword { private get; set; } = string.Empty;
    public string NewPassword { private get; set; } = string.Empty;
    public string ConfirmPassword { private get; set; } = string.Empty;

    [RelayCommand]
    private Task SaveAsync() => RunAsync(async () =>
    {
        if (NewPassword != ConfirmPassword)
        {
            ErrorMessage = loc["Password.Mismatch"];
            return;
        }
        await auth.ChangePasswordAsync(CurrentPassword, NewPassword);
        dialogs.Info(loc["Password.Changed"]);
        Completed?.Invoke(this, true);
    }, loc);

    [RelayCommand]
    private void Cancel() => Completed?.Invoke(this, false);
}
