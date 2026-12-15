using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MedicalTrading.ApiClient;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.Desktop.Core;

namespace MedicalTrading.Desktop.Login;

public sealed partial class LoginViewModel : ViewModelBase
{
    private readonly AuthApi _auth;
    private readonly ClientSettings _settings;
    private readonly ClientSettingsStore _store;
    private readonly LocalizationService _loc;
    private readonly ApiEndpoint _endpoint;

    public LoginViewModel(AuthApi auth, ClientSettings settings, ClientSettingsStore store, LocalizationService loc, ApiEndpoint endpoint)
    {
        _auth = auth;
        _settings = settings;
        _store = store;
        _loc = loc;
        _endpoint = endpoint;
        UserName = settings.LastUserName ?? string.Empty;
        SelectedLanguage = Languages.FirstOrDefault(l => l.Code == loc.CurrentLanguage) ?? Languages[0];
    }

    public event EventHandler? LoginSucceeded;

    public IReadOnlyList<LanguageOption> Languages => LocalizationService.Languages;

    public string CompanyName => _settings.CompanyName;

    public string ServerAddress => _endpoint.BaseUri.ToString();

    [ObservableProperty]
    public partial string UserName { get; set; }

    /// <summary>Set from the view (PasswordBox cannot be data-bound, by design).</summary>
    public string Password { private get; set; } = string.Empty;

    [ObservableProperty]
    public partial LanguageOption SelectedLanguage { get; set; }

    partial void OnSelectedLanguageChanged(LanguageOption value)
    {
        if (value.Code == _loc.CurrentLanguage) return;
        _loc.Apply(value.Code);
        _settings.Language = value.Code;
        _store.Save(_settings);
    }

    public void RefreshServerAddress() => OnPropertyChanged(nameof(ServerAddress));

    [RelayCommand]
    private Task LoginAsync() => RunAsync(async () =>
    {
        if (string.IsNullOrWhiteSpace(UserName) || string.IsNullOrEmpty(Password))
        {
            ErrorMessage = _loc["Login.Required"];
            return;
        }

        await _auth.LoginAsync(UserName.Trim(), Password);
        _settings.LastUserName = UserName.Trim();
        _store.Save(_settings);
        LoginSucceeded?.Invoke(this, EventArgs.Empty);
    }, _loc);
}
