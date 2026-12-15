using System.IO;
using System.Text.Json;

namespace MedicalTrading.Desktop.Core;

/// <summary>Client configuration: "Client" section of appsettings.json + the user's saved choices.</summary>
public sealed class ClientSettings
{
    public const string SectionName = "Client";

    public string ApiBaseUrl { get; set; } = "http://localhost:5080/";
    public string? CertificateThumbprint { get; set; }
    public string Language { get; set; } = "ar";
    public string CompanyName { get; set; } = "";
    public string? LastUserName { get; set; }
}

/// <summary>Persists the user-changeable settings (never passwords or tokens).</summary>
public sealed class ClientSettingsStore
{
    public static string AppDataDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MedicalTrading");

    public static string UserSettingsPath { get; } = Path.Combine(AppDataDirectory, "client-settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public void Save(ClientSettings settings)
    {
        Directory.CreateDirectory(AppDataDirectory);
        var payload = new Dictionary<string, object?>
        {
            [ClientSettings.SectionName] = new
            {
                settings.ApiBaseUrl,
                settings.CertificateThumbprint,
                settings.Language,
                settings.LastUserName,
            },
        };
        File.WriteAllText(UserSettingsPath, JsonSerializer.Serialize(payload, JsonOptions));
    }
}
