using MedicalTrading.Domain.Common;

namespace MedicalTrading.Domain.Settings;

/// <summary>
/// The SDG price of 1 USD from <see cref="EffectiveFromUtc"/> until the next rate.
/// Rates are append-only: a new rate is a new row, rows are never edited or deleted, so the
/// history is exact and every document keeps the rate it was made with.
/// </summary>
public class ExchangeRate : AuditableEntity
{
    public const int NotesMaxLength = 500;
    public const decimal MaxRate = 100_000_000m;

    /// <summary>SDG per 1 USD (e.g. 5,000).</summary>
    public decimal SdgPerUsd { get; init; }

    public DateTime EffectiveFromUtc { get; init; }

    public string? Notes { get; init; }
}
