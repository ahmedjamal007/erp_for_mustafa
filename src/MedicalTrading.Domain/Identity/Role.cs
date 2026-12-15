using MedicalTrading.Domain.Common;

namespace MedicalTrading.Domain.Identity;

/// <summary>A named set of permissions (e.g. Administrator, Cashier, Storekeeper).</summary>
public class Role : AuditableEntity
{
    public required string Name { get; set; }
    public required string NormalizedName { get; set; }
    public string? Description { get; set; }

    /// <summary>System roles are created by the application and cannot be deleted or renamed.</summary>
    public bool IsSystem { get; set; }

    public ICollection<RolePermission> Permissions { get; set; } = [];
    public ICollection<UserRole> UserRoles { get; set; } = [];
}
