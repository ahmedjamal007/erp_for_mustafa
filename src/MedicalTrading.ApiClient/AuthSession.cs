using MedicalTrading.Contracts.Auth;

namespace MedicalTrading.ApiClient;

/// <summary>The signed-in session of this client (in memory only; never written to disk).</summary>
public sealed class AuthSession
{
    public string? AccessToken { get; private set; }
    public DateTime? ExpiresAtUtc { get; private set; }
    public CurrentUserDto? User { get; private set; }

    public bool IsSignedIn => AccessToken is not null && ExpiresAtUtc > DateTime.UtcNow;

    /// <summary>Raised when the server rejects the token (expired, user deactivated, password changed elsewhere).</summary>
    public event EventHandler? SessionExpired;

    public void Start(LoginResponse login)
    {
        AccessToken = login.AccessToken;
        ExpiresAtUtc = login.ExpiresAtUtc;
        User = login.User;
    }

    public void UpdateUser(CurrentUserDto user) => User = user;

    public void End()
    {
        AccessToken = null;
        ExpiresAtUtc = null;
        User = null;
    }

    internal void NotifyExpired()
    {
        if (AccessToken is null) return;
        End();
        SessionExpired?.Invoke(this, EventArgs.Empty);
    }

    public bool Has(string permission) => User?.Has(permission) == true;
}
