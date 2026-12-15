namespace MedicalTrading.Desktop.Shell;

public sealed record HomePageViewModel(string Welcome, string Body);

/// <summary>Shown for modules that have not been built yet.</summary>
public sealed record ModulePlaceholderViewModel(string Title, string Glyph, string Body);
