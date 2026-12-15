using System.Security.Cryptography;
using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Contracts.Settings;
using MedicalTrading.Domain.Settings;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Settings;

/// <summary>The stored logo, as served to clients.</summary>
public sealed record CompanyLogoFile(byte[] Content, string ContentType, string Sha256);

public interface ICompanyProfileService
{
    Task<CompanyProfileDto> GetAsync(CancellationToken cancellationToken = default);
    Task<CompanyProfileDto> UpdateAsync(UpdateCompanyProfileRequest request, CancellationToken cancellationToken = default);
    /// <returns>Null when no logo has been uploaded.</returns>
    Task<CompanyLogoFile?> GetLogoAsync(CancellationToken cancellationToken = default);
    Task<CompanyProfileDto> SetLogoAsync(byte[] content, CancellationToken cancellationToken = default);
    Task<CompanyProfileDto> RemoveLogoAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// The single company profile of this installation (plan 03 §1). Every signed-in user may read it
/// (it is printed on documents); only administrators change it (enforced by the API).
/// </summary>
internal sealed class CompanyProfileService(IApplicationDbContext db) : ICompanyProfileService
{
    public const string PngContentType = "image/png";
    public const string JpegContentType = "image/jpeg";

    public async Task<CompanyProfileDto> GetAsync(CancellationToken cancellationToken = default)
    {
        var profile = await LoadAsync(tracking: false, cancellationToken);
        return await ToDtoAsync(profile, cancellationToken);
    }

    public async Task<CompanyProfileDto> UpdateAsync(UpdateCompanyProfileRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var errors = new Dictionary<string, string[]>();
        var name = Clean(request.Name);
        var additionalInfo = Clean(request.AdditionalInfo);
        var phones = (request.Phones ?? []).Select(p => p with { Number = Clean(p.Number) ?? "", Label = Clean(p.Label) }).ToList();
        var locations = (request.Locations ?? []).Select(l => l with { Label = Clean(l.Label), Address = Clean(l.Address) ?? "" }).ToList();
        Validate(name, additionalInfo, phones, locations, errors);
        if (errors.Count > 0)
            throw new ValidationException(errors);

        var profile = await LoadAsync(tracking: true, cancellationToken);
        if (profile.Version != request.Version)
            throw new ConflictException(
                "The company profile was modified by another user after you opened it. Reload it and apply your changes again.");

        var changed = false;
        if (profile.Name != name) { profile.Name = name!; changed = true; }
        if (profile.AdditionalInfo != additionalInfo) { profile.AdditionalInfo = additionalInfo; changed = true; }

        changed |= SyncList(profile.Phones, phones, p => p.Id, nameof(request.Phones),
            (entity, dto, order) =>
            {
                var c = entity.Number != dto.Number || entity.Label != dto.Label || entity.SortOrder != order;
                entity.Number = dto.Number;
                entity.Label = dto.Label;
                entity.SortOrder = order;
                return c;
            },
            (dto, order) => new CompanyPhone { CompanyProfileId = profile.Id, Number = dto.Number, Label = dto.Label, SortOrder = order },
            db.CompanyPhones);

        changed |= SyncList(profile.Locations, locations, l => l.Id, nameof(request.Locations),
            (entity, dto, order) =>
            {
                var c = entity.Address != dto.Address || entity.Label != dto.Label || entity.SortOrder != order;
                entity.Address = dto.Address;
                entity.Label = dto.Label;
                entity.SortOrder = order;
                return c;
            },
            (dto, order) => new CompanyLocation { CompanyProfileId = profile.Id, Address = dto.Address, Label = dto.Label, SortOrder = order },
            db.CompanyLocations);

        if (changed)
        {
            // The profile's version covers its phones and locations too, so a concurrent edit of
            // any part is detected (UPDATE ... WHERE version = loaded version).
            profile.Version = request.Version + 1;
            await db.SaveChangesAsync(cancellationToken);
        }

        return await ToDtoAsync(profile, cancellationToken);
    }

    public async Task<CompanyLogoFile?> GetLogoAsync(CancellationToken cancellationToken = default) =>
        await db.CompanyLogos.AsNoTracking()
            .Where(l => l.CompanyProfileId == CompanyProfile.SingletonId)
            .Select(l => new CompanyLogoFile(l.Content, l.ContentType, l.Sha256))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<CompanyProfileDto> SetLogoAsync(byte[] content, CancellationToken cancellationToken = default)
    {
        const string field = "Content";
        if (content is null || content.Length == 0)
            throw new ValidationException(field, "Choose a logo image.");
        if (content.Length > CompanyLogo.MaxSizeBytes)
            throw new ValidationException(field, "The logo must be 1 MB or smaller.");
        var contentType = DetectImageType(content)
            ?? throw new ValidationException(field, "The logo must be a PNG or JPEG image.");

        var profile = await LoadAsync(tracking: false, cancellationToken);
        var hash = Convert.ToHexStringLower(SHA256.HashData(content));
        var logo = await db.CompanyLogos.FirstOrDefaultAsync(l => l.CompanyProfileId == profile.Id, cancellationToken);
        if (logo is null)
        {
            db.CompanyLogos.Add(new CompanyLogo
            {
                CompanyProfileId = profile.Id,
                Content = content,
                ContentType = contentType,
                SizeBytes = content.Length,
                Sha256 = hash,
            });
        }
        else if (logo.Sha256 != hash)
        {
            logo.Content = content;
            logo.ContentType = contentType;
            logo.SizeBytes = content.Length;
            logo.Sha256 = hash;
        }
        await db.SaveChangesAsync(cancellationToken);
        return await ToDtoAsync(profile, cancellationToken);
    }

    public async Task<CompanyProfileDto> RemoveLogoAsync(CancellationToken cancellationToken = default)
    {
        var profile = await LoadAsync(tracking: false, cancellationToken);
        var logo = await db.CompanyLogos.FirstOrDefaultAsync(l => l.CompanyProfileId == profile.Id, cancellationToken);
        if (logo is not null)
        {
            db.CompanyLogos.Remove(logo);
            await db.SaveChangesAsync(cancellationToken);
        }
        return await ToDtoAsync(profile, cancellationToken);
    }

    /// <summary>PNG or JPEG, recognized by the file signature (the file name or extension is not trusted).</summary>
    internal static string? DetectImageType(ReadOnlySpan<byte> content)
    {
        ReadOnlySpan<byte> png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        ReadOnlySpan<byte> jpeg = [0xFF, 0xD8, 0xFF];
        if (content.StartsWith(png)) return PngContentType;
        if (content.StartsWith(jpeg)) return JpegContentType;
        return null;
    }

    private async Task<CompanyProfile> LoadAsync(bool tracking, CancellationToken cancellationToken)
    {
        IQueryable<CompanyProfile> query = db.CompanyProfiles.Include(p => p.Phones).Include(p => p.Locations);
        if (!tracking) query = query.AsNoTracking();
        var profile = await query.FirstOrDefaultAsync(p => p.Id == CompanyProfile.SingletonId, cancellationToken);
        if (profile is not null)
            return profile;

        // Normally created at start-up (DatabaseInitializer); created here if it is missing.
        // The fixed key means two simultaneous creations cannot both succeed.
        profile = new CompanyProfile { Id = CompanyProfile.SingletonId };
        db.CompanyProfiles.Add(profile);
        await db.SaveChangesAsync(cancellationToken);
        return profile;
    }

    private async Task<CompanyProfileDto> ToDtoAsync(CompanyProfile profile, CancellationToken cancellationToken)
    {
        var logoHash = await db.CompanyLogos.AsNoTracking()
            .Where(l => l.CompanyProfileId == profile.Id)
            .Select(l => l.Sha256)
            .FirstOrDefaultAsync(cancellationToken);

        return new CompanyProfileDto(
            profile.Name,
            profile.AdditionalInfo,
            [.. profile.Phones.OrderBy(p => p.SortOrder).ThenBy(p => p.Id).Select(p => new CompanyPhoneDto(p.Id, p.Number, p.Label))],
            [.. profile.Locations.OrderBy(l => l.SortOrder).ThenBy(l => l.Id).Select(l => new CompanyLocationDto(l.Id, l.Label, l.Address))],
            profile.IsConfigured,
            logoHash is not null,
            logoHash,
            profile.Version);
    }

    private static void Validate(string? name, string? additionalInfo, List<CompanyPhoneDto> phones,
        List<CompanyLocationDto> locations, Dictionary<string, string[]> errors)
    {
        void Add(string field, string message) =>
            errors[field] = errors.TryGetValue(field, out var existing) ? [.. existing, message] : [message];

        if (name is null)
            Add("Name", "Enter the company name.");
        else if (name.Length > CompanyProfile.NameMaxLength)
            Add("Name", $"The company name must be at most {CompanyProfile.NameMaxLength} characters.");

        if (additionalInfo?.Length > CompanyProfile.AdditionalInfoMaxLength)
            Add("AdditionalInfo", $"The additional information must be at most {CompanyProfile.AdditionalInfoMaxLength} characters.");

        if (phones.Count == 0)
            Add("Phones", "Enter at least one phone number.");
        if (phones.Count > CompanyProfile.MaxPhones)
            Add("Phones", $"At most {CompanyProfile.MaxPhones} phone numbers can be printed.");
        foreach (var (phone, i) in phones.Select((p, i) => (p, i + 1)))
        {
            if (phone.Number.Length == 0)
                Add("Phones", $"Phone {i}: enter the number.");
            else if (phone.Number.Length > CompanyPhone.NumberMaxLength || !IsPhoneNumber(phone.Number))
                Add("Phones", $"Phone {i}: '{phone.Number}' is not a valid phone number (digits, spaces, +, - and brackets only).");
            if (phone.Label?.Length > CompanyPhone.LabelMaxLength)
                Add("Phones", $"Phone {i}: the label must be at most {CompanyPhone.LabelMaxLength} characters.");
        }
        foreach (var duplicate in phones.Where(p => p.Number.Length > 0)
                     .GroupBy(p => DigitsOnly(p.Number)).Where(g => g.Count() > 1))
            Add("Phones", $"The phone number '{duplicate.First().Number}' is entered more than once.");

        if (locations.Count > CompanyProfile.MaxLocations)
            Add("Locations", $"At most {CompanyProfile.MaxLocations} locations can be printed.");
        foreach (var (location, i) in locations.Select((l, i) => (l, i + 1)))
        {
            if (location.Address.Length == 0)
                Add("Locations", $"Location {i}: enter the address.");
            else if (location.Address.Length > CompanyLocation.AddressMaxLength)
                Add("Locations", $"Location {i}: the address must be at most {CompanyLocation.AddressMaxLength} characters.");
            if (location.Label?.Length > CompanyLocation.LabelMaxLength)
                Add("Locations", $"Location {i}: the label must be at most {CompanyLocation.LabelMaxLength} characters.");
        }
    }

    /// <summary>Updates, adds and removes rows so the stored list matches the requested list and order.</summary>
    private static bool SyncList<TEntity, TDto>(
        ICollection<TEntity> existing,
        List<TDto> requested,
        Func<TDto, long?> idOf,
        string field,
        Func<TEntity, TDto, int, bool> update,
        Func<TDto, int, TEntity> create,
        DbSet<TEntity> set)
        where TEntity : Domain.Common.Entity
    {
        // Snapshot first: EF adds new rows to the navigation collection as soon as they are added to the set.
        var original = existing.ToList();
        var byId = original.ToDictionary(e => e.Id);
        var unknown = requested.Select(idOf).Where(id => id is not null && !byId.ContainsKey(id.Value)).ToList();
        if (unknown.Count > 0)
            throw new ValidationException(field, "The list was changed by another user. Reload and try again.");

        var changed = false;
        var kept = new HashSet<long>();
        for (var order = 0; order < requested.Count; order++)
        {
            var dto = requested[order];
            if (idOf(dto) is { } id && kept.Add(id))
            {
                changed |= update(byId[id], dto, order);
            }
            else
            {
                set.Add(create(dto, order));
                changed = true;
            }
        }

        foreach (var removed in original.Where(e => !kept.Contains(e.Id)))
        {
            set.Remove(removed);
            changed = true;
        }
        return changed;
    }

    private static string? Clean(string? value)
    {
        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? null : trimmed;
    }

    private static bool IsPhoneNumber(string value) =>
        value.Any(char.IsDigit) && value.All(c => char.IsDigit(c) || c is '+' or '-' or ' ' or '(' or ')');

    private static string DigitsOnly(string value) =>
        new([.. value.Where(char.IsDigit).Select(c => (char)('0' + (int)char.GetNumericValue(c)))]);
}
