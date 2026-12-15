using MedicalTrading.Api.Security;
using MedicalTrading.Application.Common.Exceptions;
using Microsoft.AspNetCore.Mvc;

namespace MedicalTrading.Api.Controllers;

/// <summary>
/// Base for all API controllers. Controllers stay thin: validate the HTTP shape, call an
/// application service, return its DTO. Business rules live in MedicalTrading.Application.
/// </summary>
[ApiController]
[Produces("application/json")]
public abstract class ApiControllerBase : ControllerBase
{
    protected long CurrentUserId => User.GetUserId() ?? throw new AuthenticationFailedException("Not signed in.");
}
