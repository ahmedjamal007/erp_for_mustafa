using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace MedicalTrading.Infrastructure.Persistence.Conventions;

/// <summary>A calendar date without time or time zone (expiry dates, document dates), stored as MySQL DATE.</summary>
internal sealed class DateOnlyConverter() : ValueConverter<DateOnly, DateTime>(
    d => d.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified),
    v => DateOnly.FromDateTime(v));
