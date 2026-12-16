using MedicalTrading.Contracts.Common;

namespace MedicalTrading.Contracts.Administration;

// ------------------------------------------------------------------ users

public record UserListItemDto(
    long Id, string UserName, string FullName, string? Phone, IReadOnlyList<string> Roles, bool IsActive, bool IsLockedOut,
    DateTime? LastLoginAtUtc);

public record UserDto(
    long Id, string UserName, string FullName, string? Phone, string? Notes, IReadOnlyList<long> RoleIds, bool IsActive,
    bool IsLockedOut, bool MustChangePassword, DateTime? LastLoginAtUtc, DateTime CreatedAtUtc, int Version);

public record CreateUserRequest(
    string UserName, string FullName, string? Phone, string? Notes, IReadOnlyList<long> RoleIds, string Password, bool MustChangePassword);

/// <summary>The user name cannot be changed. <see cref="Version"/> is the one that was loaded.</summary>
public record UpdateUserRequest(string FullName, string? Phone, string? Notes, IReadOnlyList<long> RoleIds, bool IsActive, int Version);

/// <summary>Set by an administrator (plan 08 U2). Ends the user's open sessions and unlocks the account.</summary>
public record SetPasswordRequest(string NewPassword, bool MustChangePassword);

public record UserQuery : PagedRequest
{
    public bool IncludeInactive { get; init; } = true;
}

// ------------------------------------------------------------------ roles

public record RoleOptionDto(long Id, string Name, string? Description);

/// <param name="MaxDiscountPercent">The largest invoice discount users of this role may give (plan 10 P7).</param>
public record RoleDto(long Id, string Name, string? Description, bool IsSystem, IReadOnlyList<string> Permissions, int UserCount, int Version,
    decimal MaxDiscountPercent = 0);

/// <param name="Permissions">Codes from the catalog (MedicalTrading.Contracts.Security.Permissions).</param>
public record SaveRoleRequest(string Name, string? Description, IReadOnlyList<string> Permissions, int Version, decimal MaxDiscountPercent = 0);

// ------------------------------------------------------------------ audit log

public enum AuditActionDto
{
    Create = 1, Update = 2, Delete = 3, SoftDelete = 4, LoginSucceeded = 10, LoginFailed = 11, PasswordChanged = 12, SensitiveOperation = 20,
}

public record AuditEntryDto(
    long Id, DateTime TimestampUtc, long? UserId, string? UserName, AuditActionDto Action, string? EntityType, string? EntityId,
    /// <summary>JSON: for updates { "Field": { "old": …, "new": … } }, for creates / deletes the values, otherwise details.</summary>
    string? Changes, string? ClientMachine, string? ClientIp);

/// <summary>Dates are local calendar days of the Main Computer, inclusive.</summary>
public record AuditQuery : PagedRequest
{
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public long? UserId { get; init; }
    public AuditActionDto? Action { get; init; }
    public string? EntityType { get; init; }
}
