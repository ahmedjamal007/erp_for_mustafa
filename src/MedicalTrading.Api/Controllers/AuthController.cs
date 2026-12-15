using MedicalTrading.Application.Identity;
using MedicalTrading.Contracts;
using MedicalTrading.Contracts.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace MedicalTrading.Api.Controllers;

public sealed class AuthController(IAuthService authService) : ApiControllerBase
{
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Login)]
    [HttpPost(ApiRoutes.Auth.Login)]
    public Task<LoginResponse> Login(LoginRequest request, CancellationToken cancellationToken) =>
        authService.LoginAsync(request, cancellationToken);

    [HttpGet(ApiRoutes.Auth.Me)]
    public Task<CurrentUserDto> Me(CancellationToken cancellationToken) =>
        authService.GetCurrentUserAsync(CurrentUserId, cancellationToken);

    [HttpPost(ApiRoutes.Auth.ChangePassword)]
    public Task<LoginResponse> ChangePassword(ChangePasswordRequest request, CancellationToken cancellationToken) =>
        authService.ChangePasswordAsync(CurrentUserId, request, cancellationToken);
}
