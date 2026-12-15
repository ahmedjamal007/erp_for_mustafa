namespace MedicalTrading.Domain.Identity;

/// <summary>
/// Grants one permission code (see MedicalTrading.Contracts.Security.Permissions) to a role.
/// Permissions are code-defined constants; roles are data the administrator manages.
/// </summary>
public class RolePermission
{
    public long RoleId { get; set; }
    public Role Role { get; set; } = null!;
    public required string Permission { get; set; }
}
