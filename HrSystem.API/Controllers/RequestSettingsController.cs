using HrSystem.API.Authorization;
using HrSystem.API.Controllers.Shared;
using HrSystem.Application.Features.RequestSettings;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HrSystem.API.Controllers;

/// <summary>
/// D-02: an organization's own setup of the 8 system request types (enable, manager step, attachment, names, order).
/// The sub-types (vacation types and the others) are managed under api/RequestTypes/{kind}.
/// </summary>
[Route("api/request-settings")]
[Authorize]
public class RequestSettingsController : APIBaseController
{
    private readonly ISender _mediator;

    public RequestSettingsController(ISender mediator) => _mediator = mediator;

    /// <summary>The organization's request type settings. HR reads them; only admins change them.</summary>
    [HttpGet("types")]
    [Authorize(Policy = Policies.HrStaff)]
    public async Task<IActionResult> GetTypes()
    {
        var result = await _mediator.Send(new GetTenantRequestTypeSettingsQuery());
        return result.Match(Ok, Problem);
    }

    [HttpPut("types")]
    [Authorize(Policy = Policies.Admins)]
    public async Task<IActionResult> UpdateTypes([FromBody] UpdateTenantRequestTypeSettingsCommand command)
    {
        var result = await _mediator.Send(command);
        return result.Match(Ok, Problem);
    }
}
