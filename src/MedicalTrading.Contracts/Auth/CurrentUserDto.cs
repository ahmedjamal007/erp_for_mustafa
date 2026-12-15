namespace MedicalTrading.Contracts.Auth;

/// <summary>
/// The signed-in user and what they may do. Clients use <see cref="Permissions"/> only to
/// show/hide UI; the API enforces every permission again on the server.
/// </summary>
public record CurrentUserDto(
    long Id,
    string UserName,
    string FullName,
    bool MustChangePassword,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> Permissions)
{
    public bool Has(string permission) => Permissions.Contains(permission, StringComparer.Ordinal);
}
