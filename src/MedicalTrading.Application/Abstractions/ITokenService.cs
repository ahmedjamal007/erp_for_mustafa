using MedicalTrading.Domain.Identity;

namespace MedicalTrading.Application.Abstractions;

public interface ITokenService
{
    (string Token, DateTime ExpiresAtUtc) CreateAccessToken(User user);
}
