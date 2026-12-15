namespace MedicalTrading.Contracts.Http;

/// <summary>Headers every client sends so the audit trail can tell which computer did what.</summary>
public static class ClientHeaders
{
    public const string Machine = "X-Client-Machine";
    public const string AppVersion = "X-Client-Version";
}
