using MedicalTrading.ApiClient.Http;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.Auth;

namespace MedicalTrading.ApiClient.Endpoints;

public sealed class AuthApi(ApiConnection api, AuthSession session)
{
    public async Task<CurrentUserDto> LoginAsync(string userName, string password, CancellationToken ct = default)
    {
        var response = await api.PostAsync<LoginRequest, LoginResponse>(ApiRoutes.Auth.Login, new LoginRequest(userName, password), ct);
        session.Start(response);
        return response.User;
    }

    public async Task<CurrentUserDto> RefreshCurrentUserAsync(CancellationToken ct = default)
    {
        var user = await api.GetAsync<CurrentUserDto>(ApiRoutes.Auth.Me, ct);
        session.UpdateUser(user);
        return user;
    }

    public async Task ChangePasswordAsync(string currentPassword, string newPassword, CancellationToken ct = default)
    {
        var response = await api.PostAsync<ChangePasswordRequest, LoginResponse>(
            ApiRoutes.Auth.ChangePassword, new ChangePasswordRequest(currentPassword, newPassword), ct);
        session.Start(response); // the server rotated the security stamp: use the new token
    }

    public void Logout() => session.End();
}
