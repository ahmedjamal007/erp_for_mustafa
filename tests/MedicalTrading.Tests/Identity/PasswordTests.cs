using MedicalTrading.Application.Abstractions;
using MedicalTrading.Application.Identity;
using MedicalTrading.Contracts.Security;
using MedicalTrading.Infrastructure.Identity;

namespace MedicalTrading.Tests.Identity;

public sealed class PasswordTests
{
    private readonly PasswordHasher _hasher = new();

    [Fact]
    public void Hash_verifies_only_the_original_password()
    {
        var hash = _hasher.Hash("Secret123");
        Assert.NotEqual("Secret123", hash);
        Assert.Equal(PasswordCheck.Success, _hasher.Verify(hash, "Secret123"));
        Assert.Equal(PasswordCheck.Failed, _hasher.Verify(hash, "secret123"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-valid-hash")]
    public void Invalid_stored_hash_never_matches(string storedHash) =>
        Assert.Equal(PasswordCheck.Failed, _hasher.Verify(storedHash, "anything"));

    [Theory]
    [InlineData("abc12", false)]        // too short
    [InlineData("abcdefghij", false)]   // no digit
    [InlineData("1234567890", false)]   // no letter
    [InlineData("Pharma2026", true)]
    public void Password_policy(string password, bool valid) =>
        Assert.Equal(valid, PasswordPolicy.Validate(password, 8).Count == 0);

    [Fact]
    public void Permission_codes_are_unique_and_lowercase()
    {
        Assert.NotEmpty(Permissions.All);
        Assert.Equal(Permissions.All.Count, Permissions.All.Distinct().Count());
        Assert.All(Permissions.All, p => Assert.Equal(p.ToLowerInvariant(), p));
    }
}
