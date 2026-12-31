using HrSystem.API.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using HrSystem.API.Controllers.Shared;
using HrSystem.Application.Features.Auth.Commands.Login;
using HrSystem.Application.Features.Auth.Commands.Logout;
using HrSystem.Application.Features.Auth.Commands.Refresh;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HrSystem.API.Controllers;

[EnableRateLimiting(RateLimits.Auth)]
[Route("api/[controller]")]
[AllowAnonymous]
public class AuthController : APIBaseController
{
    private readonly ISender _mediator;

    public AuthController(ISender mediator)
    {
        _mediator = mediator;
    }

    /// <summary>
    /// Authenticates a user and returns a JWT token
    /// </summary>
    /// <param name="command">Login credentials (username and password)</param>
    /// <returns>JWT token with user information and roles</returns>
    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginCommand command)
    {
        var result = await _mediator.Send(command);

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>Exchanges a refresh token for a new access token; the refresh token is rotated (single use).</summary>
    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh([FromBody] RefreshSessionCommand command)
    {
        var result = await _mediator.Send(command);
        return result.Match(response => Ok(response), errors => Problem(errors));
    }

    /// <summary>Revokes the refresh token of this device.</summary>
    [HttpPost("logout")]
    public async Task<IActionResult> Logout([FromBody] LogoutCommand command)
    {
        var result = await _mediator.Send(command);
        return result.Match(response => Ok(response), errors => Problem(errors));
    }
}
