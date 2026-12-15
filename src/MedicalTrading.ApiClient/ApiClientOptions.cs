namespace MedicalTrading.ApiClient;

public sealed class ApiClientOptions
{
    /// <summary>e.g. https://main-pc:5443/ or http://192.168.1.10:5080/</summary>
    public string BaseUrl { get; set; } = "http://localhost:5080/";

    /// <summary>
    /// Optional SHA-256 / SHA-1 thumbprint of the API's self-signed HTTPS certificate. When set, that exact
    /// certificate is accepted even if Windows does not trust it (certificate pinning), so the
    /// certificate does not have to be installed on every client computer.
    /// </summary>
    public string? CertificateThumbprint { get; set; }

    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>Identifies the calling computer in the server's audit trail.</summary>
    public string ClientMachine { get; set; } = Environment.MachineName;

    public string ClientVersion { get; set; } = "0.0.0";
}
