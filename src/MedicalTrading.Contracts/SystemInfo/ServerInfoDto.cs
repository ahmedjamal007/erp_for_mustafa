namespace MedicalTrading.Contracts.SystemInfo;

/// <summary>Returned by the anonymous "test connection" endpoint.</summary>
/// <param name="UnderMaintenance">A database restore is running: requests are refused until it ends.</param>
public record ServerInfoDto(string ApplicationName, string Version, DateTime ServerTimeUtc, bool DatabaseOnline, bool UnderMaintenance = false);
