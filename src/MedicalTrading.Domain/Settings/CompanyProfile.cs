using MedicalTrading.Domain.Common;

namespace MedicalTrading.Domain.Settings;

/// <summary>
/// The client company that owns this installation (one database = one company). Printed on the
/// header of invoices, receipts and statements. Exactly one row exists: it is created at start-up.
/// </summary>
public class CompanyProfile : AuditableEntity
{
    /// <summary>The only row's key. A fixed key makes a second row impossible (primary-key violation).</summary>
    public const long SingletonId = 1;

    public const int NameMaxLength = 200;
    public const int AdditionalInfoMaxLength = 2000;
    public const int MaxPhones = 10;
    public const int MaxLocations = 10;

    /// <summary>Empty until an administrator fills in the company information.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Free multi-line text printed under the header (licence no., tax no., email...).</summary>
    public string? AdditionalInfo { get; set; }

    public ICollection<CompanyPhone> Phones { get; set; } = [];
    public ICollection<CompanyLocation> Locations { get; set; } = [];

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Name);
}

/// <summary>One phone number of the company; all of them are printed on the invoice header.</summary>
public class CompanyPhone : AuditableEntity
{
    public const int NumberMaxLength = 30;
    public const int LabelMaxLength = 50;

    public long CompanyProfileId { get; set; }
    public required string Number { get; set; }
    /// <summary>Optional, e.g. "Sales" or "Accounts".</summary>
    public string? Label { get; set; }
    public int SortOrder { get; set; }
}

/// <summary>An address of the company (printed on the header). An address only, not a branch with its own stock.</summary>
public class CompanyLocation : AuditableEntity
{
    public const int LabelMaxLength = 100;
    public const int AddressMaxLength = 500;

    public long CompanyProfileId { get; set; }
    /// <summary>Optional, e.g. "Main store".</summary>
    public string? Label { get; set; }
    public required string Address { get; set; }
    public int SortOrder { get; set; }
}

/// <summary>
/// The company logo, kept in its own table so reading the profile never loads the image.
/// Stored in the database so it is included in backups. The image bytes are not copied
/// into the audit trail; the audit records the new hash and size instead.
/// </summary>
public class CompanyLogo : AuditableEntity
{
    public const int MaxSizeBytes = 1024 * 1024;

    public long CompanyProfileId { get; set; }

    [NotAudited]
    public byte[] Content { get; set; } = [];

    /// <summary>image/png or image/jpeg, detected from the file content.</summary>
    public required string ContentType { get; set; }
    public int SizeBytes { get; set; }
    /// <summary>SHA-256 (hex) of the content. Clients use it to cache the image.</summary>
    public required string Sha256 { get; set; }
}
