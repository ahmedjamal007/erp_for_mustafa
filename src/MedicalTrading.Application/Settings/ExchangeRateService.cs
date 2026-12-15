using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Contracts.Common;
using MedicalTrading.Contracts.Settings;
using MedicalTrading.Domain.Settings;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Settings;

public interface IExchangeRateService
{
    Task<CurrentExchangeRateDto> GetCurrentAsync(CancellationToken cancellationToken = default);
    Task<PagedResult<ExchangeRateDto>> GetHistoryAsync(ExchangeRateQuery query, CancellationToken cancellationToken = default);
    /// <summary>Adds a new rate, in effect from now. Existing rates are never changed.</summary>
    Task<ExchangeRateDto> SetAsync(SetExchangeRateRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// SDG per 1 USD (plan 03 §2). Append-only: each new rate is a new row. "Today" means the
/// local calendar day of the Main Computer (the API host's time zone).
/// </summary>
internal sealed class ExchangeRateService(IApplicationDbContext db, TimeProvider clock, Notifications.INotificationSink? notifications = null)
    : IExchangeRateService
{
    /// <summary>Matches the database column (decimal 18,4).</summary>
    public const int MaxDecimals = 4;

    public async Task<CurrentExchangeRateDto> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var current = await Project(db.ExchangeRates.Where(r => r.EffectiveFromUtc <= now)
                .OrderByDescending(r => r.EffectiveFromUtc).ThenByDescending(r => r.Id))
            .FirstOrDefaultAsync(cancellationToken);

        var todayStartUtc = LocalDayStartUtc(DateOnly.FromDateTime(ToLocal(now)));
        return new CurrentExchangeRateDto(current, current is not null && current.EffectiveFromUtc >= todayStartUtc);
    }

    public async Task<PagedResult<ExchangeRateDto>> GetHistoryAsync(ExchangeRateQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.From is { } f && query.To is { } t && f > t)
            throw new ValidationException(nameof(query.From), "The start date must be on or before the end date.");

        var rates = db.ExchangeRates.AsQueryable();
        if (query.From is { } from)
        {
            var fromUtc = LocalDayStartUtc(from);
            rates = rates.Where(r => r.EffectiveFromUtc >= fromUtc);
        }
        if (query.To is { } to)
        {
            var toUtc = LocalDayStartUtc(to.AddDays(1));
            rates = rates.Where(r => r.EffectiveFromUtc < toUtc);
        }

        var page = Math.Max(query.Page, 1);
        var pageSize = Math.Clamp(query.PageSize, 1, PagedRequest.MaxPageSize);
        var total = await rates.CountAsync(cancellationToken);
        var items = await Project(rates.OrderByDescending(r => r.EffectiveFromUtc).ThenByDescending(r => r.Id)
                .Skip((page - 1) * pageSize).Take(pageSize))
            .ToListAsync(cancellationToken);
        return new PagedResult<ExchangeRateDto>(items, page, pageSize, total);
    }

    public async Task<ExchangeRateDto> SetAsync(SetExchangeRateRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var errors = new Dictionary<string, string[]>();
        if (request.SdgPerUsd <= 0)
            errors[nameof(request.SdgPerUsd)] = ["The rate must be greater than zero."];
        else if (request.SdgPerUsd > ExchangeRate.MaxRate)
            errors[nameof(request.SdgPerUsd)] = [$"The rate must be at most {ExchangeRate.MaxRate:N0}."];
        else if (decimal.Round(request.SdgPerUsd, MaxDecimals) != request.SdgPerUsd)
            errors[nameof(request.SdgPerUsd)] = [$"The rate can have at most {MaxDecimals} decimal places."];

        var notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
        if (notes?.Length > ExchangeRate.NotesMaxLength)
            errors[nameof(request.Notes)] = [$"Notes must be at most {ExchangeRate.NotesMaxLength} characters."];
        if (errors.Count > 0)
            throw new ValidationException(errors);

        var rate = new ExchangeRate
        {
            SdgPerUsd = request.SdgPerUsd,
            EffectiveFromUtc = clock.GetUtcNow().UtcDateTime,
            Notes = notes,
        };
        db.ExchangeRates.Add(rate);
        // Today's rate is set: the "rate not set" alert is done (plan 07 §2).
        if (notifications is not null)
            await notifications.CloseTypeAsync(Domain.Notifications.NotificationType.ExchangeRateNotSet, null, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        return await Project(db.ExchangeRates.Where(r => r.Id == rate.Id)).SingleAsync(cancellationToken);
    }

    /// <summary>Adds the name of the user who entered each rate (deactivated users included).</summary>
    private IQueryable<ExchangeRateDto> Project(IQueryable<ExchangeRate> rates) =>
        from r in rates.AsNoTracking()
        join u in db.Users.IgnoreQueryFilters().AsNoTracking() on r.CreatedByUserId equals u.Id into users
        from u in users.DefaultIfEmpty()
        select new ExchangeRateDto(r.Id, r.SdgPerUsd, r.EffectiveFromUtc, r.Notes, r.CreatedByUserId,
            u == null ? null : u.FullName);

    private DateTime ToLocal(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(utc, clock.LocalTimeZone);

    /// <summary>The UTC instant at which the given local calendar day starts on the Main Computer.</summary>
    private DateTime LocalDayStartUtc(DateOnly day)
    {
        var zone = clock.LocalTimeZone;
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local)) // midnight skipped by a daylight-saving change
            local = local.AddMinutes(30);
        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }
}
