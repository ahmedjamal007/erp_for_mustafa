namespace MedicalTrading.Contracts.Settings;

/// <summary>One entry of the exchange-rate history (SDG per 1 USD).</summary>
public record ExchangeRateDto(
    long Id,
    decimal SdgPerUsd,
    DateTime EffectiveFromUtc,
    string? Notes,
    long? EnteredByUserId,
    string? EnteredByName);

/// <summary>
/// The rate in effect now. <see cref="Rate"/> is null when no rate was ever entered.
/// <see cref="IsSetToday"/> is false when no rate was entered today (the Main Computer's local date):
/// the rate changes daily, so clients show a warning.
/// </summary>
public record CurrentExchangeRateDto(ExchangeRateDto? Rate, bool IsSetToday);

public record SetExchangeRateRequest(decimal SdgPerUsd, string? Notes);

/// <summary>History filter. Dates are inclusive local calendar days of the Main Computer.</summary>
public record ExchangeRateQuery
{
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 100;
}
