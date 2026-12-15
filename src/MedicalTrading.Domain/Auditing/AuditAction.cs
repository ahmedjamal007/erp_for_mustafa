namespace MedicalTrading.Domain.Auditing;

public enum AuditAction
{
    Create = 1,
    Update = 2,
    Delete = 3,
    SoftDelete = 4,
    LoginSucceeded = 10,
    LoginFailed = 11,
    PasswordChanged = 12,
    /// <summary>Sensitive business operations (approvals, price overrides, stock adjustments...).</summary>
    SensitiveOperation = 20,
}
