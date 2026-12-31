using Microsoft.AspNetCore.RateLimiting;
using HrSystem.API.Authorization;
using HrSystem.API.Controllers.Shared;
using HrSystem.Application.Features.Users.Commands.ActivateAccount;
using HrSystem.Application.Features.Users.Commands.ChangeMyPassword;
using HrSystem.Application.Features.Users.Commands.ChangeUserRole;
using HrSystem.Application.Features.Users.Commands.CreateUserWithBranchRoles;
using HrSystem.Application.Features.Users.Commands.DeactivateAccount;
using HrSystem.Application.Features.Users.Commands.FlagDerivedPasswords;
using HrSystem.Application.Features.Users.Commands.ResetUserPassword;
using HrSystem.Application.Features.Users.Commands.UpdateAccountSettings;
using HrSystem.Application.Features.Users.Commands.UpdateUser;
using HrSystem.Application.Features.Users.Queries.GetAccountSettings;
using HrSystem.Application.Features.Users.Queries.GetUsersList;
using HrSystem.Application.Features.Users.Queries.GetUserById;
using HrSystem.Application.Features.Users.Queries.GetMyRoles;
using HrSystem.Domain.Entities.Account;
using HrSystem.Shared.Constants;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace HrSystem.API.Controllers;

[Route("api/[controller]")]
[Authorize]
public class UsersController : APIBaseController
{
    private readonly ISender _mediator;

    public UsersController(ISender mediator)
    {
        _mediator = mediator;
    }

    /// <summary>
    /// Create a user with roles scoped to specific branches
    /// </summary>
    [HttpPost]
    [Authorize(Policy = Policies.HrManagers)]
    public async Task<IActionResult> CreateUser([FromBody] CreateUserWithBranchRolesCommand command)
    {
        var result = await _mediator.Send(command);

        return result.Match(
            response => CreatedAtAction(nameof(CreateUser), new { id = response.Data!.UserId }, response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Get a paginated list of users with optional filters
    /// </summary>
    [HttpGet]
    [Authorize(Policy = Policies.HrStaff)]
    public async Task<IActionResult> GetUsers(
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? searchTerm = null,
        [FromQuery] bool? isActive = null,
        [FromQuery] Guid? branchId = null,
        [FromQuery] Guid? roleId = null,
        [FromQuery] string? sortBy = null,
        [FromQuery] bool sortDescending = false)
    {
        var query = new GetUsersListQuery(
            pageNumber,
            pageSize,
            searchTerm,
            isActive,
            branchId,
            roleId,
            sortBy,
            sortDescending);

        var result = await _mediator.Send(query);

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Get user by id
    /// </summary>
    [HttpGet("{id:guid}")]
    [Authorize(Policy = Policies.HrStaff)]
    public async Task<IActionResult> GetUserById(Guid id)
    {
        var result = await _mediator.Send(new GetUserByIdQuery(id));
        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Update user basic information
    /// </summary>
    [HttpPut("{id:guid}")]
    [Authorize(Policy = Policies.HrManagers)]
    public async Task<IActionResult> UpdateUser(Guid id, [FromBody] UpdateUserCommand command)
    {
        if (id != command.Id)
        {
            return BadRequest("ID mismatch");
        }

        var result = await _mediator.Send(command);
        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Deactivate user account
    /// </summary>
    [HttpPost("{id:guid}/deactivate")]
    [Authorize(Policy = Policies.HrManagers)]
    public async Task<IActionResult> DeactivateAccount(Guid id)
    {
        var result = await _mediator.Send(new DeactivateAccountCommand(id));
        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Activate user account
    /// </summary>
    [HttpPost("{id:guid}/activate")]
    [Authorize(Policy = Policies.HrManagers)]
    public async Task<IActionResult> ActivateAccount(Guid id)
    {
        var result = await _mediator.Send(new ActivateAccountCommand(id));
        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Change user roles for a specific branch
    /// </summary>
    [HttpPut("{id:guid}/roles")]
    [Authorize(Policy = Policies.HrManagers)]
    public async Task<IActionResult> ChangeUserRole(Guid id, [FromBody] ChangeUserRoleCommand command)
    {
        if (id != command.UserId)
        {
            return BadRequest("User ID mismatch");
        }

        var result = await _mediator.Send(command);
        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Get account settings for a specific user (id is the user id; EMP-09)
    /// </summary>
    [HttpGet("{id:guid}/account-settings")]
    [Authorize(Policy = Policies.HrManagers)]
    public async Task<IActionResult> GetAccountSettings(Guid id)
    {
        var result = await _mediator.Send(new GetAccountSettingsQuery(id));
        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Update account settings (username, email, status)
    /// </summary>
    [HttpPut("{id:guid}/account-settings")]
    [Authorize(Policy = Policies.HrManagers)]
    public async Task<IActionResult> UpdateAccountSettings(Guid id, [FromBody] UpdateAccountSettingsCommand command)
    {
        if (id != command.UserId)
        {
            return BadRequest("User ID mismatch");
        }

        var result = await _mediator.Send(command);
        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Reset user password (Admin action)
    /// </summary>
    [HttpPost("{id:guid}/reset-password")]
    [EnableRateLimiting(RateLimits.Auth)]
    [Authorize(Policy = Policies.HrManagers)]
    public async Task<IActionResult> ResetUserPassword(Guid id, [FromBody] ResetUserPasswordCommand command)
    {
        if (id != command.UserId)
        {
            return BadRequest("User ID mismatch");
        }

        var result = await _mediator.Send(command);
        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// SEC-21: mark every account still on the pre-P1 password derived from the National ID as
    /// must-change-password. Run once after deploying P1; running it again is harmless.
    /// </summary>
    [HttpPost("flag-derived-passwords")]
    [Authorize(Policy = Policies.PlatformAdmin)]
    public async Task<IActionResult> FlagDerivedPasswords()
    {
        var result = await _mediator.Send(new FlagDerivedPasswordsCommand());
        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Change the current user's own password (self-service — any authenticated user)
    /// </summary>
    [HttpPost("me/change-password")]
    [EnableRateLimiting(RateLimits.Auth)]
    [Authorize(Policy = Policies.AnyUser)]
    public async Task<IActionResult> ChangeMyPassword([FromBody] ChangeMyPasswordCommand command)
    {
        var result = await _mediator.Send(command);
        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// The caller's own account settings (profile security tab; EMP-09)
    /// </summary>
    [HttpGet("me/account-settings")]
    [Authorize(Policy = Policies.AnyUser)]
    public async Task<IActionResult> GetMyAccountSettings()
    {
        var result = await _mediator.Send(GetAccountSettingsQuery.Me());
        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Get roles for the current logged-in user
    /// </summary>
    [HttpGet("me/roles")]
    [Authorize(Policy = Policies.AnyUser)]
    public async Task<IActionResult> GetMyRoles()
    {
        var result = await _mediator.Send(new GetMyRolesQuery());
        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }
}
