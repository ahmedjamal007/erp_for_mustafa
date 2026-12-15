namespace MedicalTrading.Contracts.SystemInfo;

/// <summary>Returned by the anonymous "test connection" endpoint.</summary>
public record ServerInfoDto(string ApplicationName, string Version, DateTime ServerTimeUtc, bool DatabaseOnline);
