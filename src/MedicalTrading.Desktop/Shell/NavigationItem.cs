namespace MedicalTrading.Desktop.Shell;

/// <summary>
/// One entry in the left navigation. <see cref="RequiredPermission"/> hides the entry from users
/// who may not use the module (the API enforces the same permission independently).
/// </summary>
public sealed record NavigationItem(string Title, string Glyph, string? RequiredPermission, Func<object> CreatePage);
