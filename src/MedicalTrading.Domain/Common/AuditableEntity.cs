namespace MedicalTrading.Domain.Common;

/// <summary>
/// Entity whose creation/modification is stamped automatically and whose changes are
/// written to the audit trail. <see cref="Version"/> is an optimistic-concurrency token:
/// if two users edit the same record, the second save is rejected instead of silently
/// overwriting the first user's work.
/// </summary>
public abstract class AuditableEntity : Entity
{
    public DateTime CreatedAtUtc { get; set; }
    public long? CreatedByUserId { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public long? UpdatedByUserId { get; set; }

    /// <summary>Incremented on every update. Clients send back the version they loaded.</summary>
    public int Version { get; set; }
}
