namespace MedicalTrading.Application.Abstractions;

/// <summary>Who is making the current request, and from which computer.</summary>
public interface ICurrentUser
{
    long? UserId { get; }
    string? UserName { get; }
    string? ClientMachine { get; }
    string? ClientIp { get; }
    bool IsAuthenticated => UserId.HasValue;
}
