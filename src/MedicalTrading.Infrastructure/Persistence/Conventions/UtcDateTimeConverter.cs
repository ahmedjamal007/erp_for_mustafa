using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace MedicalTrading.Infrastructure.Persistence.Conventions;

/// <summary>
/// All timestamps are stored in UTC. MySQL DATETIME has no time-zone, so values read back
/// are tagged as UTC here; the client converts to local time only for display.
/// </summary>
internal sealed class UtcDateTimeConverter() : ValueConverter<DateTime, DateTime>(
    v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(),
    v => DateTime.SpecifyKind(v, DateTimeKind.Utc));
