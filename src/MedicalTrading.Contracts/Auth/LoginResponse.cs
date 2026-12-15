namespace MedicalTrading.Contracts.Auth;

public record LoginResponse(string AccessToken, DateTime ExpiresAtUtc, CurrentUserDto User);
