namespace MedicalTrading.Domain.Auditing;

/// <summary>
/// Append-only record of who did what, when, and from which computer.
/// Written automatically for every change to an auditable entity, plus explicit security events.
/// </summary>
public class AuditLog
{
    public long Id { get; set; }
    public DateTime TimestampUtc { get; set; }
    public long? UserId { get; set; }
    public string? UserName { get; set; }
    public AuditAction Action { get; set; }
    public string? EntityType { get; set; }
    public string? EntityId { get; set; }
    /// <summary>JSON: { "Property": { "old": ..., "new": ... } } or free-form details.</summary>
    public string? Changes { get; set; }
    public string? ClientMachine { get; set; }
    public string? ClientIp { get; set; }
}
