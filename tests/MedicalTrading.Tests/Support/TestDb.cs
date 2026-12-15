using MedicalTrading.Application.Abstractions;
using MedicalTrading.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Tests.Support;

/// <summary>In-memory AppDbContext with the real model, conventions and audit trail.</summary>
internal static class TestDb
{
    public static AppDbContext Create(ICurrentUser? user = null, TimeProvider? clock = null, string? name = null)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(name ?? Guid.NewGuid().ToString())
            .Options;
        return new AppDbContext(options, user ?? new TestUser(), clock ?? TimeProvider.System);
    }
}

internal sealed class TestUser(long? id = 1, string? name = "tester") : ICurrentUser
{
    public long? UserId { get; } = id;
    public string? UserName { get; } = name;
    public string? ClientMachine => "TEST-PC";
    public string? ClientIp => "127.0.0.1";
}

/// <summary>Records the live events a service publishes.</summary>
internal sealed class FakeLiveEvents : MedicalTrading.Application.Abstractions.ILiveEvents
{
    public List<string> Published { get; } = [];
    public void Publish(string eventName) => Published.Add(eventName);
}

internal sealed class FakeClock(DateTime utcNow) : TimeProvider
{
    public DateTime UtcNow { get; set; } = utcNow;
    /// <summary>The "Main Computer" time zone (UTC by default, so tests do not depend on the test machine).</summary>
    public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;
    public override DateTimeOffset GetUtcNow() => new(UtcNow, TimeSpan.Zero);
    public override TimeZoneInfo LocalTimeZone => Zone;
}
