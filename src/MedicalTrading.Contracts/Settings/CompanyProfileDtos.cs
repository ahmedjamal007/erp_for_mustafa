namespace MedicalTrading.Contracts.Settings;

/// <summary>The company information printed on the header of invoices, receipts and statements.</summary>
public record CompanyProfileDto(
    string Name,
    string? AdditionalInfo,
    IReadOnlyList<CompanyPhoneDto> Phones,
    IReadOnlyList<CompanyLocationDto> Locations,
    bool IsConfigured,
    bool HasLogo,
    /// <summary>Changes whenever the logo changes (SHA-256); null when there is no logo.</summary>
    string? LogoHash,
    /// <summary>Send back unchanged on update (detects concurrent edits).</summary>
    int Version);

/// <param name="Id">Null for a new phone.</param>
public record CompanyPhoneDto(long? Id, string Number, string? Label);

/// <param name="Id">Null for a new location.</param>
public record CompanyLocationDto(long? Id, string? Label, string Address);

/// <summary>Replaces the whole profile: phones/locations missing from the lists are removed. The order of the lists is the print order.</summary>
public record UpdateCompanyProfileRequest(
    string Name,
    string? AdditionalInfo,
    IReadOnlyList<CompanyPhoneDto> Phones,
    IReadOnlyList<CompanyLocationDto> Locations,
    int Version);

/// <summary>PNG or JPEG, at most 1 MB. Serialized as base64 in JSON.</summary>
public record UploadCompanyLogoRequest(byte[] Content);
