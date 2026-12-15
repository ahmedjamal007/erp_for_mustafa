using MedicalTrading.ApiClient.Endpoints;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Application.Settings;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Contracts.Settings;
using MedicalTrading.Domain.Identity;
using MedicalTrading.Domain.Settings;
using MedicalTrading.Infrastructure.Persistence;
using MedicalTrading.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Tests.Settings;

public sealed class ExchangeRateServiceTests : IDisposable
{
    // The Main Computer is at UTC+2 (Khartoum).
    private static readonly TimeZoneInfo Khartoum =
        TimeZoneInfo.CreateCustomTimeZone("Test/Khartoum", TimeSpan.FromHours(2), "Khartoum", "Khartoum");

    private readonly FakeClock _clock = new(new DateTime(2026, 12, 15, 8, 0, 0, DateTimeKind.Utc)) { Zone = Khartoum };
    private readonly AppDbContext _db;
    private readonly ExchangeRateService _service;

    public ExchangeRateServiceTests()
    {
        _db = TestDb.Create(new TestUser(1, "admin"), _clock);
        _service = new ExchangeRateService(_db, _clock);
    }

    public void Dispose() => _db.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task SeedUserAsync()
    {
        _db.Users.Add(new User
        {
            Id = 1, UserName = "admin", NormalizedUserName = "ADMIN", FullName = "System Administrator", PasswordHash = "x",
        });
        await _db.SaveChangesAsync(Ct);
    }

    private async Task<ExchangeRateDto> SetAtAsync(DateTime utc, decimal rate, string? notes = null)
    {
        _clock.UtcNow = utc;
        return await _service.SetAsync(new SetExchangeRateRequest(rate, notes), Ct);
    }

    [Fact]
    public async Task No_rate_yet()
    {
        var current = await _service.GetCurrentAsync(Ct);

        Assert.Null(current.Rate);
        Assert.False(current.IsSetToday);
    }

    [Fact]
    public async Task Set_rate_becomes_current_and_records_who_entered_it()
    {
        await SeedUserAsync();

        var set = await _service.SetAsync(new SetExchangeRateRequest(5000m, "  bank rate  "), Ct);
        var current = await _service.GetCurrentAsync(Ct);

        Assert.Equal(5000m, set.SdgPerUsd);
        Assert.Equal("bank rate", set.Notes);
        Assert.Equal(_clock.UtcNow, set.EffectiveFromUtc);
        Assert.Equal("System Administrator", set.EnteredByName);
        Assert.Equal(set, current.Rate);
        Assert.True(current.IsSetToday);
    }

    [Fact]
    public async Task The_latest_rate_wins_and_older_rates_are_kept_unchanged()
    {
        var first = await SetAtAsync(new DateTime(2026, 12, 15, 6, 0, 0, DateTimeKind.Utc), 5000m);
        await SetAtAsync(new DateTime(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc), 5100m);

        Assert.Equal(5100m, (await _service.GetCurrentAsync(Ct)).Rate!.SdgPerUsd);
        var stored = await _db.ExchangeRates.OrderBy(r => r.Id).ToListAsync(Ct);
        Assert.Equal(2, stored.Count);
        Assert.Equal(5000m, stored[0].SdgPerUsd);
        Assert.Equal(first.EffectiveFromUtc, stored[0].EffectiveFromUtc);
        Assert.Equal(1, stored[0].Version);
    }

    [Fact]
    public async Task Today_follows_the_Main_Computer_local_day()
    {
        // 21:30 UTC = 23:30 on 15 December in Khartoum.
        await SetAtAsync(new DateTime(2026, 12, 15, 21, 30, 0, DateTimeKind.Utc), 5000m);
        Assert.True((await _service.GetCurrentAsync(Ct)).IsSetToday);

        // 22:30 UTC = 00:30 on 16 December in Khartoum: a new day, the rate is still in effect.
        _clock.UtcNow = new DateTime(2026, 12, 15, 22, 30, 0, DateTimeKind.Utc);
        var current = await _service.GetCurrentAsync(Ct);
        Assert.False(current.IsSetToday);
        Assert.Equal(5000m, current.Rate!.SdgPerUsd);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(100000001)]
    [InlineData(5000.12345)]
    public async Task Invalid_rates_are_rejected(double rate)
    {
        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            _service.SetAsync(new SetExchangeRateRequest((decimal)rate, null), Ct));

        Assert.Contains(nameof(SetExchangeRateRequest.SdgPerUsd), ex.Errors.Keys);
        Assert.Empty(await _db.ExchangeRates.ToListAsync(Ct));
    }

    [Fact]
    public async Task Four_decimal_places_are_accepted()
    {
        var set = await _service.SetAsync(new SetExchangeRateRequest(5000.1234m, null), Ct);
        Assert.Equal(5000.1234m, set.SdgPerUsd);
    }

    [Fact]
    public async Task Notes_longer_than_500_characters_are_rejected()
    {
        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            _service.SetAsync(new SetExchangeRateRequest(5000m, new string('x', ExchangeRate.NotesMaxLength + 1)), Ct));
        Assert.Contains(nameof(SetExchangeRateRequest.Notes), ex.Errors.Keys);
    }

    [Fact]
    public async Task History_filters_by_local_days_newest_first_with_paging()
    {
        // Local (UTC+2) days: 13 Dec 23:00, 14 Dec 00:30, 14 Dec 12:00, 15 Dec 10:00.
        await SetAtAsync(new DateTime(2026, 12, 13, 21, 0, 0, DateTimeKind.Utc), 4900m);
        await SetAtAsync(new DateTime(2026, 12, 13, 22, 30, 0, DateTimeKind.Utc), 4950m);
        await SetAtAsync(new DateTime(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc), 5000m);
        await SetAtAsync(new DateTime(2026, 12, 15, 8, 0, 0, DateTimeKind.Utc), 5100m);

        var day14 = await _service.GetHistoryAsync(new ExchangeRateQuery { From = new(2026, 12, 14), To = new(2026, 12, 14) }, Ct);
        Assert.Equal([5000m, 4950m], day14.Items.Select(r => r.SdgPerUsd));

        var page2 = await _service.GetHistoryAsync(new ExchangeRateQuery { Page = 2, PageSize = 3 }, Ct);
        Assert.Equal(4, page2.TotalCount);
        Assert.Equal([4900m], page2.Items.Select(r => r.SdgPerUsd));
    }

    [Fact]
    public async Task History_rejects_a_start_date_after_the_end_date()
    {
        await Assert.ThrowsAsync<ValidationException>(() => _service.GetHistoryAsync(
            new ExchangeRateQuery { From = new(2026, 12, 15), To = new(2026, 12, 14) }, Ct));
    }

    [Fact]
    public void Client_builds_the_history_query_string()
    {
        var route = ExchangeRatesApi.HistoryRoute(new ExchangeRateQuery { From = new(2026, 12, 1), To = new(2026, 12, 15), PageSize = 500 });
        Assert.Equal("api/v1/exchange-rates?page=1&pageSize=500&from=2026-12-01&to=2026-12-15", route);
    }

    [Fact]
    public void Rate_permissions_are_in_the_catalog()
    {
        Assert.Contains(Permissions.Rates.View, Permissions.All);
        Assert.Contains(Permissions.Rates.Manage, Permissions.All);
    }
}
