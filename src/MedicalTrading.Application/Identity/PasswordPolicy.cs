namespace MedicalTrading.Application.Identity;

public static class PasswordPolicy
{
    public static IReadOnlyList<string> Validate(string? password, int minLength)
    {
        var errors = new List<string>();
        if (string.IsNullOrEmpty(password) || password.Length < minLength)
            errors.Add($"Password must be at least {minLength} characters long.");
        if (password is not null)
        {
            if (!password.Any(char.IsLetter)) errors.Add("Password must contain at least one letter.");
            if (!password.Any(char.IsDigit)) errors.Add("Password must contain at least one digit.");
        }
        return errors;
    }

    public static string NormalizeUserName(string userName) => userName.Trim().ToUpperInvariant();
}
