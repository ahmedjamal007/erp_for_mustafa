namespace MedicalTrading.Domain.Common;

/// <summary>Base type for every persisted entity.</summary>
public abstract class Entity
{
    public long Id { get; set; }
}
