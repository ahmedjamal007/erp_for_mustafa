using MedicalTrading.Application.Abstractions;
using MedicalTrading.Contracts.Sales;
using Microsoft.EntityFrameworkCore;

namespace MedicalTrading.Application.Common;

/// <summary>The company header printed on invoices, receipts and vouchers.</summary>
internal static class PrintHeaders
{
    public static async Task<PrintHeaderDto> LoadAsync(IApplicationDbContext db, CancellationToken cancellationToken)
    {
        var profile = await db.CompanyProfiles.AsNoTracking().Include(p => p.Phones).Include(p => p.Locations).FirstOrDefaultAsync(cancellationToken);
        var logo = await db.CompanyLogos.AsNoTracking().Select(l => l.Content).FirstOrDefaultAsync(cancellationToken);
        return new PrintHeaderDto(profile?.Name ?? "", profile?.AdditionalInfo,
            [.. (profile?.Phones ?? []).OrderBy(p => p.SortOrder).Select(p => string.IsNullOrEmpty(p.Label) ? p.Number : $"{p.Label}: {p.Number}")],
            [.. (profile?.Locations ?? []).OrderBy(l => l.SortOrder).Select(l => string.IsNullOrEmpty(l.Label) ? l.Address : $"{l.Label}: {l.Address}")],
            logo);
    }
}
