using MedicalTrading.Application.Common.Exceptions;
using MedicalTrading.Application.Settings;
using MedicalTrading.Contracts.Settings;
using MedicalTrading.Domain.Auditing;
using MedicalTrading.Domain.Settings;
using MedicalTrading.Infrastructure.Persistence;
using MedicalTrading.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Tests.Settings;

public sealed class CompanyProfileServiceTests : IDisposable
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 9, 9, 9];

    private readonly string _dbName = Guid.NewGuid().ToString();
    private readonly AppDbContext _db;
    private readonly CompanyProfileService _service;

    public CompanyProfileServiceTests()
    {
        _db = TestDb.Create(name: _dbName);
        _service = new CompanyProfileService(_db);
    }

    public void Dispose() => _db.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static UpdateCompanyProfileRequest Valid(int version) => new(
        "  Al Shifa Medical Trading  ",
        "Licence 123\nTax 456",
        [new(null, "+249 912 345 678", "Sales"), new(null, "0123-456789", null)],
        [new(null, "Main store", "Khartoum, Street 15")],
        version);

    [Fact]
    public async Task Get_creates_the_empty_profile_when_it_is_missing()
    {
        var profile = await _service.GetAsync(Ct);

        Assert.False(profile.IsConfigured);
        Assert.Equal("", profile.Name);
        Assert.Empty(profile.Phones);
        Assert.False(profile.HasLogo);
        Assert.Equal(CompanyProfile.SingletonId, (await _db.CompanyProfiles.SingleAsync(Ct)).Id);
    }

    [Fact]
    public async Task Update_saves_trimmed_values_and_keeps_list_order()
    {
        var initial = await _service.GetAsync(Ct);

        var saved = await _service.UpdateAsync(Valid(initial.Version), Ct);

        Assert.True(saved.IsConfigured);
        Assert.Equal("Al Shifa Medical Trading", saved.Name);
        Assert.Equal(["+249 912 345 678", "0123-456789"], saved.Phones.Select(p => p.Number));
        Assert.Equal("Sales", saved.Phones[0].Label);
        Assert.Equal("Khartoum, Street 15", Assert.Single(saved.Locations).Address);
        Assert.Equal(initial.Version + 1, saved.Version);
    }

    [Fact]
    public async Task Update_reorders_edits_and_removes_phones_and_bumps_the_version()
    {
        var first = await _service.UpdateAsync(Valid((await _service.GetAsync(Ct)).Version), Ct);
        var a = first.Phones[0];
        var b = first.Phones[1];

        // Only phones change: B first, A's number edited, then a new phone; the location is removed.
        var second = await _service.UpdateAsync(new UpdateCompanyProfileRequest(
            first.Name, first.AdditionalInfo,
            [b, a with { Number = "+249 999 000 111" }, new(null, "555", "Accounts")],
            [], first.Version), Ct);

        Assert.Equal([b.Id, a.Id, second.Phones[2].Id], second.Phones.Select(p => p.Id));
        Assert.Equal("+249 999 000 111", second.Phones[1].Number);
        Assert.Empty(second.Locations);
        Assert.Equal(first.Version + 1, second.Version);
        Assert.Equal(0, await _db.CompanyLocations.CountAsync(Ct));
    }

    [Fact]
    public async Task Update_with_nothing_changed_keeps_the_version()
    {
        var first = await _service.UpdateAsync(Valid((await _service.GetAsync(Ct)).Version), Ct);

        var again = await _service.UpdateAsync(new UpdateCompanyProfileRequest(
            first.Name, first.AdditionalInfo, first.Phones, first.Locations, first.Version), Ct);

        Assert.Equal(first.Version, again.Version);
    }

    [Fact]
    public async Task Update_with_an_old_version_is_a_conflict()
    {
        var initial = await _service.GetAsync(Ct);
        await _service.UpdateAsync(Valid(initial.Version), Ct);

        await Assert.ThrowsAsync<ConflictException>(() => _service.UpdateAsync(Valid(initial.Version), Ct));
    }

    [Fact]
    public async Task Update_requires_a_name_and_at_least_one_phone()
    {
        var initial = await _service.GetAsync(Ct);

        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            _service.UpdateAsync(new UpdateCompanyProfileRequest("  ", null, [], [], initial.Version), Ct));

        Assert.Contains("Name", ex.Errors.Keys);
        Assert.Contains("Phones", ex.Errors.Keys);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("0912#345")]
    [InlineData("1234567890123456789012345678901")] // 31 characters
    public async Task Update_rejects_invalid_phone_numbers(string number)
    {
        var initial = await _service.GetAsync(Ct);

        var ex = await Assert.ThrowsAsync<ValidationException>(() => _service.UpdateAsync(
            new UpdateCompanyProfileRequest("Company", null, [new(null, number, null)], [], initial.Version), Ct));

        Assert.Contains("Phones", ex.Errors.Keys);
    }

    [Fact]
    public async Task Update_rejects_the_same_phone_twice_even_when_written_differently()
    {
        var initial = await _service.GetAsync(Ct);

        var ex = await Assert.ThrowsAsync<ValidationException>(() => _service.UpdateAsync(
            new UpdateCompanyProfileRequest("Company", null,
                [new(null, "0912 345 678", null), new(null, "0912-345-678", null)], [], initial.Version), Ct));

        Assert.Contains(ex.Errors["Phones"], e => e.Contains("more than once", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Update_rejects_an_id_that_is_not_one_of_the_company_phones()
    {
        var initial = await _service.GetAsync(Ct);

        await Assert.ThrowsAsync<ValidationException>(() => _service.UpdateAsync(
            new UpdateCompanyProfileRequest("Company", null, [new(9999, "0912", null)], [], initial.Version), Ct));
    }

    [Fact]
    public async Task A_second_profile_row_cannot_be_created()
    {
        await _service.GetAsync(Ct);

        await using var other = TestDb.Create(name: _dbName);
        other.CompanyProfiles.Add(new CompanyProfile { Id = CompanyProfile.SingletonId });
        await Assert.ThrowsAnyAsync<Exception>(() => other.SaveChangesAsync(Ct));
    }

    [Theory]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0 }, "image/png")]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xDB }, "image/jpeg")]
    [InlineData(new byte[] { 0x47, 0x49, 0x46, 0x38, 0x39, 0x61 }, null)] // GIF
    [InlineData(new byte[] { 0x25, 0x50, 0x44, 0x46 }, null)] // PDF
    public void Logo_type_is_detected_from_the_content(byte[] content, string? expected) =>
        Assert.Equal(expected, CompanyProfileService.DetectImageType(content));

    [Fact]
    public async Task Set_logo_stores_the_image_and_audits_only_its_hash()
    {
        var profile = await _service.SetLogoAsync(Png, Ct);

        Assert.True(profile.HasLogo);
        var file = await _service.GetLogoAsync(Ct);
        Assert.NotNull(file);
        Assert.Equal(Png, file.Content);
        Assert.Equal("image/png", file.ContentType);
        Assert.Equal(profile.LogoHash, file.Sha256);

        var audit = await _db.AuditLogs.SingleAsync(a => a.EntityType == nameof(CompanyLogo), Ct);
        Assert.Contains(file.Sha256, audit.Changes, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(Png), audit.Changes, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Replacing_and_removing_the_logo()
    {
        var first = await _service.SetLogoAsync(Png, Ct);
        var replaced = await _service.SetLogoAsync(Jpeg, Ct);

        Assert.NotEqual(first.LogoHash, replaced.LogoHash);
        Assert.Equal(1, await _db.CompanyLogos.CountAsync(Ct));
        Assert.Equal("image/jpeg", (await _service.GetLogoAsync(Ct))!.ContentType);

        var removed = await _service.RemoveLogoAsync(Ct);
        Assert.False(removed.HasLogo);
        Assert.Null(await _service.GetLogoAsync(Ct));
        Assert.Contains(await _db.AuditLogs.ToListAsync(Ct), a => a.EntityType == nameof(CompanyLogo) && a.Action == AuditAction.Delete);
    }

    [Fact]
    public async Task Set_logo_rejects_other_file_types_and_files_over_1_MB()
    {
        await Assert.ThrowsAsync<ValidationException>(() => _service.SetLogoAsync([], Ct));
        await Assert.ThrowsAsync<ValidationException>(() => _service.SetLogoAsync([0x47, 0x49, 0x46, 0x38], Ct));

        var tooBig = new byte[CompanyLogo.MaxSizeBytes + 1];
        Png.CopyTo(tooBig, 0);
        await Assert.ThrowsAsync<ValidationException>(() => _service.SetLogoAsync(tooBig, Ct));
    }
}
