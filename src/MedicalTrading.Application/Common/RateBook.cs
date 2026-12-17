using MedicalTrading.Application.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Common;

/// <summary>Exchange rates and local dates shared by the money documents (plan 11 P4 / P12).</summary>
internal sealed class RateBook(IApplicationDbContext db, TimeProvider clock)
{
    public DateTime UtcNow => clock.GetUtcNow().UtcDateTime;

    public DateOnly Today => LocalDate(UtcNow);

    public DateOnly LocalDate(DateTime utc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), clock.LocalTimeZone));

    /// <summary>The UTC instant at which a local calendar day starts.</summary>
    public DateTime DayStartUtc(DateOnly day)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (clock.LocalTimeZone.IsInvalidTime(local)) local = local.AddMinutes(30);
        return TimeZoneInfo.ConvertTimeToUtc(local, clock.LocalTimeZone);
    }

    /// <summary>The business moment of a document dated <paramref name="day"/>: now for today, otherwise noon of that day.</summary>
    public DateTime MomentOf(DateOnly day) => day >= Today ? UtcNow : DayStartUtc(day).AddHours(12);

    /// <summary>SDG per USD in force on <paramref name="day"/> (the last rate set before the day ended); null when none.</summary>
    public async Task<decimal?> RateOnAsync(DateOnly day, CancellationToken cancellationToken)
    {
        var limit = day >= Today ? UtcNow : DayStartUtc(day.AddDays(1));
        return await db.ExchangeRates.AsNoTracking().Where(r => r.EffectiveFromUtc <= limit)
            .OrderByDescending(r => r.EffectiveFromUtc).ThenByDescending(r => r.Id)
            .Select(r => (decimal?)r.SdgPerUsd).FirstOrDefaultAsync(cancellationToken);
    }

    public static decimal Round2(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    /// <summary>Rounded down to cents (never settles more than was paid).</summary>
    public static decimal Floor2(decimal value) => decimal.Floor(value * 100) / 100;

    public static decimal? Usd(decimal sdg, decimal? rate) => rate is > 0 ? Round2(sdg / rate.Value) : null;
}
