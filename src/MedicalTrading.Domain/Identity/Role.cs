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

    /// <summary>The largest invoice discount (in % of the subtotal) users of this role may give (plan 10 P7). 0 = none.</summary>
    public decimal MaxDiscountPercent { get; set; }

    public ICollection<RolePermission> Permissions { get; set; } = [];
    public ICollection<UserRole> UserRoles { get; set; } = [];
}
