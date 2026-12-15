using MedicalTrading.Api.Security;
using MedicalTrading.Application.Settings;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Contracts.Settings;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;

namespace MedicalTrading.Api.Controllers.Settings;

/// <summary>The company profile printed on document headers. Read by everyone, changed by administrators.</summary>
public sealed class CompanyController(ICompanyProfileService company) : ApiControllerBase
{
    [HttpGet(ApiRoutes.Company.Prefix)]
    public Task<CompanyProfileDto> Get(CancellationToken cancellationToken) =>
        company.GetAsync(cancellationToken);

    [HasPermission(Permissions.Administration.Settings)]
    [HttpPut(ApiRoutes.Company.Prefix)]
    public Task<CompanyProfileDto> Update(UpdateCompanyProfileRequest request, CancellationToken cancellationToken) =>
        company.UpdateAsync(request, cancellationToken);

    /// <summary>The logo image (404 when there is none). Clients cache it by <see cref="CompanyProfileDto.LogoHash"/>.</summary>
    [HttpGet(ApiRoutes.Company.Logo)]
    [Produces("image/png", "image/jpeg", "application/problem+json")]
    public async Task<IActionResult> GetLogo(CancellationToken cancellationToken)
    {
        var logo = await company.GetLogoAsync(cancellationToken);
        if (logo is null)
            return Problem(statusCode: StatusCodes.Status404NotFound, title: "Not found", detail: "No company logo has been uploaded.");
        return File(logo.Content, logo.ContentType, lastModified: null, entityTag: new EntityTagHeaderValue($"\"{logo.Sha256}\""));
    }

    [HasPermission(Permissions.Administration.Settings)]
    [HttpPut(ApiRoutes.Company.Logo)]
    public Task<CompanyProfileDto> SetLogo(UploadCompanyLogoRequest request, CancellationToken cancellationToken) =>
        company.SetLogoAsync(request.Content, cancellationToken);

    [HasPermission(Permissions.Administration.Settings)]
    [HttpDelete(ApiRoutes.Company.Logo)]
    public Task<CompanyProfileDto> RemoveLogo(CancellationToken cancellationToken) =>
        company.RemoveLogoAsync(cancellationToken);
}
