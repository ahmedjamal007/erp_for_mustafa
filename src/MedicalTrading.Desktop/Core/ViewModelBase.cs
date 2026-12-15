using CommunityToolkit.Mvvm.ComponentModel;
using MedicalTrading.ApiClient.Http;

namespace MedicalTrading.Desktop.Core;

public abstract partial class ViewModelBase : ObservableObject
{
    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    /// <summary>
    /// Runs a server call with a busy indicator. Expected failures (validation, permission,
    /// network) are shown in <see cref="ErrorMessage"/>; anything else reaches the global handler.
    /// </summary>
    protected async Task RunAsync(Func<Task> action, LocalizationService? loc = null)
    {
        if (IsBusy) return;
        IsBusy = true;
        ErrorMessage = null;
        try
        {
            await action();
        }
        catch (ApiConnectionException ex)
        {
            ErrorMessage = loc is null ? ex.Message : string.Format(System.Globalization.CultureInfo.CurrentCulture, loc["Error.Connection"], ex.Server);
        }
        catch (ApiException ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
