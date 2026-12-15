using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MedicalTrading.ApiClient;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.Desktop.Core;
using Microsoft.Extensions.Options;

namespace MedicalTrading.Desktop.Login;

/// <summary>Lets the user point this computer at the Main Computer and test the connection.</summary>
public sealed partial class ServerSettingsViewModel : ViewModelBase
{
    private readonly ApiEndpoint _endpoint;
    private readonly ApiClientOptions _clientOptions;
    private readonly SystemApi _systemApi;
    private readonly ClientSettings _settings;
    private readonly ClientSettingsStore _store;
    private readonly LocalizationService _loc;
    private readonly string _originalAddress;
    private readonly string? _originalThumbprint;

    public ServerSettingsViewModel(ApiEndpoint endpoint, IOptions<ApiClientOptions> clientOptions, SystemApi systemApi,
        ClientSettings settings, ClientSettingsStore store, LocalizationService loc)
    {
        _endpoint = endpoint;
        _clientOptions = clientOptions.Value;
        _systemApi = systemApi;
        _settings = settings;
        _store = store;
        _loc = loc;
        _originalAddress = endpoint.BaseUri.ToString();
        _originalThumbprint = _clientOptions.CertificateThumbprint;
        Address = _originalAddress;
        Thumbprint = _originalThumbprint ?? string.Empty;
    }

    public event EventHandler? Closed;

    [ObservableProperty]
    public partial string Address { get; set; }

    [ObservableProperty]
    public partial string Thumbprint { get; set; }

    [ObservableProperty]
    public partial string? SuccessMessage { get; set; }

    [RelayCommand]
    private Task TestAsync() => RunAsync(async () =>
    {
        SuccessMessage = null;
        if (!ApplyCandidate()) return;
        var info = await _systemApi.GetInfoAsync();
        SuccessMessage = string.Format(CultureInfo.CurrentCulture, _loc["Server.Online"], info.Version,
            info.DatabaseOnline ? _loc["Server.DbOnline"] : _loc["Server.DbOffline"]);
    }, _loc);

    [RelayCommand]
    private void Save()
    {
        if (!ApplyCandidate()) return;
        _settings.ApiBaseUrl = _endpoint.BaseUri.ToString();
        _settings.CertificateThumbprint = _clientOptions.CertificateThumbprint;
        _store.Save(_settings);
        Closed?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Cancel()
    {
        _endpoint.Change(_originalAddress);
        _clientOptions.CertificateThumbprint = _originalThumbprint;
        Closed?.Invoke(this, EventArgs.Empty);
    }

    private bool ApplyCandidate()
    {
        if (!ApiEndpoint.TryParse(Address, out var uri))
        {
            ErrorMessage = _loc["Server.InvalidAddress"];
            return false;
        }
        ErrorMessage = null;
        _endpoint.Change(uri!.ToString());
        _clientOptions.CertificateThumbprint = string.IsNullOrWhiteSpace(Thumbprint) ? null : Thumbprint.Trim();
        Address = uri.ToString();
        return true;
    }
}
