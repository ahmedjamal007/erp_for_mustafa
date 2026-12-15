using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.Contracts.Settings;
using MedicalTrading.Desktop.Core;

namespace MedicalTrading.Desktop.Modules.Settings;

public sealed partial class PhoneRow : ObservableObject
{
    public long? Id { get; init; }

    [ObservableProperty]
    public partial string Number { get; set; } = "";

    [ObservableProperty]
    public partial string? Label { get; set; }
}

public sealed partial class LocationRow : ObservableObject
{
    public long? Id { get; init; }

    [ObservableProperty]
    public partial string? Label { get; set; }

    [ObservableProperty]
    public partial string Address { get; set; } = "";
}

/// <summary>
/// Company tab (plan 03 §1): the details printed on every invoice header, with a live preview.
/// The logo is uploaded or removed immediately; the other fields are saved with Save.
/// </summary>
public sealed partial class CompanyProfileViewModel(CompanyApi api, LocalizationService loc, Dialogs dialogs)
    : ViewModelBase, ISettingsTab
{
    private const int MaxLogoBytes = 1024 * 1024;

    private int _version;
    private string? _logoHash;

    public string Title => loc["Settings.Tab.Company"];

    public ObservableCollection<PhoneRow> Phones { get; } = [];
    public ObservableCollection<LocationRow> Locations { get; } = [];

    [ObservableProperty]
    public partial string Name { get; set; } = "";

    [ObservableProperty]
    public partial string? AdditionalInfo { get; set; }

    [ObservableProperty]
    public partial BitmapImage? Logo { get; set; }

    /// <summary>Confirmation of the last successful action (cleared on the next one).</summary>
    [ObservableProperty]
    public partial string? StatusMessage { get; set; }

    public Task LoadAsync() => RunAsync(async () => await ApplyAsync(await api.GetAsync()), loc);

    [RelayCommand]
    private Task ReloadAsync() => RunAsync(async () =>
    {
        StatusMessage = null;
        await ApplyAsync(await api.GetAsync());
    }, loc);

    [RelayCommand]
    private Task SaveAsync() => RunAsync(async () =>
    {
        StatusMessage = null;
        var saved = await api.UpdateAsync(new UpdateCompanyProfileRequest(
            Name,
            AdditionalInfo,
            [.. Phones.Select(p => new CompanyPhoneDto(p.Id, p.Number, p.Label))],
            [.. Locations.Select(l => new CompanyLocationDto(l.Id, l.Label, l.Address))],
            _version));
        await ApplyAsync(saved);
        StatusMessage = loc["Company.Saved"];
        WeakReferenceMessenger.Default.Send(new CompanyProfileChangedMessage(saved));
    }, loc);

    [RelayCommand]
    private void AddPhone() => Phones.Add(new PhoneRow());

    [RelayCommand]
    private void RemovePhone(PhoneRow? row) { if (row is not null) Phones.Remove(row); }

    [RelayCommand]
    private void MovePhoneUp(PhoneRow? row) => Move(Phones, row, -1);

    [RelayCommand]
    private void MovePhoneDown(PhoneRow? row) => Move(Phones, row, +1);

    [RelayCommand]
    private void AddLocation() => Locations.Add(new LocationRow());

    [RelayCommand]
    private void RemoveLocation(LocationRow? row) { if (row is not null) Locations.Remove(row); }

    [RelayCommand]
    private void MoveLocationUp(LocationRow? row) => Move(Locations, row, -1);

    [RelayCommand]
    private void MoveLocationDown(LocationRow? row) => Move(Locations, row, +1);

    [RelayCommand]
    private async Task ChooseLogoAsync()
    {
        var path = dialogs.OpenFile(loc["Common.ImageFilter"]);
        if (path is null) return;
        if (new FileInfo(path).Length > MaxLogoBytes)
        {
            ErrorMessage = loc["Company.LogoTooLarge"];
            return;
        }
        var content = await File.ReadAllBytesAsync(path);
        await RunAsync(async () =>
        {
            StatusMessage = null;
            var profile = await api.SetLogoAsync(content);
            await ApplyLogoAsync(profile);
            StatusMessage = loc["Company.LogoSaved"];
            WeakReferenceMessenger.Default.Send(new CompanyProfileChangedMessage(profile));
        }, loc);
    }

    [RelayCommand]
    private Task RemoveLogoAsync()
    {
        if (Logo is null || !dialogs.Confirm(loc["Company.ConfirmRemoveLogo"]))
            return Task.CompletedTask;
        return RunAsync(async () =>
        {
            StatusMessage = null;
            var profile = await api.RemoveLogoAsync();
            await ApplyLogoAsync(profile);
            WeakReferenceMessenger.Default.Send(new CompanyProfileChangedMessage(profile));
        }, loc);
    }

    private async Task ApplyAsync(CompanyProfileDto profile)
    {
        _version = profile.Version;
        Name = profile.Name;
        AdditionalInfo = profile.AdditionalInfo;

        Phones.Clear();
        foreach (var p in profile.Phones)
            Phones.Add(new PhoneRow { Id = p.Id, Number = p.Number, Label = p.Label });
        if (Phones.Count == 0)
            Phones.Add(new PhoneRow()); // at least one phone is required: offer an empty row

        Locations.Clear();
        foreach (var l in profile.Locations)
            Locations.Add(new LocationRow { Id = l.Id, Label = l.Label, Address = l.Address });

        await ApplyLogoAsync(profile);
    }

    private async Task ApplyLogoAsync(CompanyProfileDto profile)
    {
        if (!profile.HasLogo)
        {
            Logo = null;
            _logoHash = null;
            return;
        }
        if (profile.LogoHash == _logoHash && Logo is not null)
            return;
        Logo = ToImage(await api.GetLogoAsync());
        _logoHash = profile.LogoHash;
    }

    private static BitmapImage ToImage(byte[] content)
    {
        using var stream = new MemoryStream(content);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static void Move<T>(ObservableCollection<T> list, T? item, int delta)
    {
        if (item is null) return;
        var from = list.IndexOf(item);
        var to = from + delta;
        if (from < 0 || to < 0 || to >= list.Count) return;
        list.Move(from, to);
    }
}
