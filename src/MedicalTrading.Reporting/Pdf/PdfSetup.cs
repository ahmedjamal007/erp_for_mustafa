using QuestPDF.Drawing;
using QuestPDF.Infrastructure;

namespace MedicalTrading.Reporting.Pdf;

/// <summary>QuestPDF licence and fonts, set once for every document.</summary>
internal static class PdfSetup
{
    public const string Font = "Tahoma";
    private static readonly Lazy<bool> Done = new(Setup);

    public static void Ensure() => _ = Done.Value;

    private static bool Setup()
    {
        // QuestPDF Community licence (free under USD 1M yearly revenue, plan 10 P14).
        QuestPDF.Settings.License = LicenseType.Community;
        // Tahoma (with Arabic) ships with every Windows. It is registered from the Windows fonts folder, not shipped with the app,
        // so every PC prints the same; only if it is missing are the other installed fonts allowed.
        var folder = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        var registered = 0;
        foreach (var file in (string[])["tahoma.ttf", "tahomabd.ttf"])
        {
            var path = Path.Combine(folder, file);
            if (!File.Exists(path)) continue;
            FontManager.RegisterFontFromStream(new MemoryStream(File.ReadAllBytes(path)));
            registered++;
        }
        if (registered == 0) QuestPDF.Settings.UseSystemFonts = true;
        return true;
    }
}
