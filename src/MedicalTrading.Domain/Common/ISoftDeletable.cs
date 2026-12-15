namespace MedicalTrading.Domain.Common;

/// <summary>
/// Records that are referenced by financial history (products, customers, suppliers...)
/// must never be physically deleted. They are flagged instead and hidden by a global query filter.
/// </summary>
public interface ISoftDeletable
{
    bool IsDeleted { get; set; }
    DateTime? DeletedAtUtc { get; set; }
    long? DeletedByUserId { get; set; }
}
