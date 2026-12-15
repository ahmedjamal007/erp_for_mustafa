using MedicalTrading.Domain.Common;

namespace MedicalTrading.Domain.Identity;

/// <summary>A person who can sign in to the system (employee, cashier, manager...).</summary>
public class User : AuditableEntity, ISoftDeletable
{
    public required string UserName { get; set; }
    /// <summary>Upper-cased user name used for case-insensitive unique lookups.</summary>
    public required string NormalizedUserName { get; set; }
    public required string FullName { get; set; }

    [NotAudited]
    public string PasswordHash { get; set; } = string.Empty;

    /// <summary>Changes whenever credentials or access change; invalidates issued tokens.</summary>
    [NotAudited]
    public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("N");

    public bool IsActive { get; set; } = true;
    public bool MustChangePassword { get; set; }

    // Sign-in bookkeeping: tracked through LoginSucceeded/LoginFailed audit events instead.
    [NotAudited] public int AccessFailedCount { get; set; }
    [NotAudited] public DateTime? LockoutEndUtc { get; set; }
    [NotAudited] public DateTime? LastLoginAtUtc { get; set; }

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAtUtc { get; set; }
    public long? DeletedByUserId { get; set; }

    public ICollection<UserRole> UserRoles { get; set; } = [];

    public void RotateSecurityStamp() => SecurityStamp = Guid.NewGuid().ToString("N");

    public bool IsLockedOut(DateTime utcNow) => LockoutEndUtc is { } end && end > utcNow;
}
