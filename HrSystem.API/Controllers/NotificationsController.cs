using HrSystem.API.Authorization;
using HrSystem.API.Controllers.Shared;
using HrSystem.Application.Features.Notifications;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HrSystem.API.Controllers;

/// <summary>P12: the caller's own in-app notifications (the bell and the mobile inbox).</summary>
[Route("api/[controller]")]
[Authorize(Policy = Policies.AnyUser)]
public class NotificationsController(ISender mediator) : APIBaseController
{
    [HttpGet]
    public async Task<IActionResult> GetMine([FromQuery] bool unreadOnly = false, [FromQuery] int pageNumber = 1, [FromQuery] int pageSize = 20)
    {
        var result = await mediator.Send(new GetMyNotificationsQuery(unreadOnly, pageNumber, pageSize));
        return result.Match(Ok, Problem);
    }

    [HttpGet("unread-count")]
    public async Task<IActionResult> GetUnreadCount()
    {
        var result = await mediator.Send(new GetUnreadNotificationCountQuery());
        return result.Match(Ok, Problem);
    }

    [HttpPost("{id:guid}/read")]
    public async Task<IActionResult> MarkRead(Guid id)
    {
        var result = await mediator.Send(new MarkNotificationReadCommand(id));
        return result.Match(Ok, Problem);
    }

    [HttpPost("read-all")]
    public async Task<IActionResult> MarkAllRead()
    {
        var result = await mediator.Send(new MarkAllNotificationsReadCommand());
        return result.Match(Ok, Problem);
    }
}

/// <summary>P12 / M6: push registration of the caller's devices (FCM tokens).</summary>
[Route("api/devices")]
[Authorize(Policy = Policies.AnyUser)]
public class DevicesController(ISender mediator) : APIBaseController
{
    [HttpPost("fcm-token")]
    public async Task<IActionResult> Register([FromBody] RegisterDeviceCommand command)
    {
        var result = await mediator.Send(command);
        return result.Match(Ok, Problem);
    }

    [HttpDelete("fcm-token")]
    public async Task<IActionResult> Remove([FromBody] RemoveDeviceCommand command)
    {
        var result = await mediator.Send(command);
        return result.Match(Ok, Problem);
    }
}
