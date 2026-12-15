namespace MedicalTrading.Application.Abstractions;

public enum PasswordCheck
{
    Failed,
    Success,
    /// <summary>Correct, but hashed with outdated settings: re-hash and save.</summary>
    SuccessRehashNeeded,
}

public interface IPasswordHasher
{
    string Hash(string password);
    PasswordCheck Verify(string hashedPassword, string providedPassword);
}
