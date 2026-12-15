namespace MedicalTrading.Domain.Common;

/// <summary>Excludes a property's value from the audit trail (e.g. password hashes).</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class NotAuditedAttribute : Attribute;
