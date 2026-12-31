using HrSystem.Application.Features.Organizations.Common;
using HrSystem.API.Authorization;
using HrSystem.API.Controllers.Shared;
using HrSystem.Application.Features.Attendance.Devices;
using HrSystem.Domain.Enums;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace HrSystem.API.Controllers;

/// <summary>
/// SEC-10: registered attendance terminals (fingerprint devices). HR managers register a device for
/// their branch and get its API key once; the device then sends punches with the key in X-Device-Key.
/// </summary>
[Route("api/Attendance/devices")]
[Authorize]
[RequiresModule(PlanModule.Biometric)] // ORG-06
public class AttendanceDevicesController(ISender mediator) : APIBaseController
{
    public const string DeviceKeyHeader = "X-Device-Key";

    public sealed record RegisterDeviceForm(Guid BranchId, string Name);
    public sealed record DevicePunchForm(string EmployeeCode, AttendancePunchType PunchType, DateTime? EventTime);

    /// <summary>Devices of a branch (HRM: own branch; OA: any branch of the organization).</summary>
    [HttpGet]
    [Authorize(Policy = Policies.HrManagers)]
    public async Task<IActionResult> GetDevices([FromQuery] Guid? branchId)
    {
        var result = await mediator.Send(new GetAttendanceDevicesQuery(branchId));
        return result.Match(Ok, Problem);
    }

    /// <summary>Registers a device. The response carries the API key; it is not shown again.</summary>
    [HttpPost]
    [Authorize(Policy = Policies.HrManagers)]
    public async Task<IActionResult> RegisterDevice([FromBody] RegisterDeviceForm form)
    {
        var result = await mediator.Send(new RegisterAttendanceDeviceCommand(form.BranchId, form.Name));
        return result.Match(Ok, Problem);
    }

    /// <summary>Deactivates a device; its key stops working at once.</summary>
    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Policies.HrManagers)]
    public async Task<IActionResult> DeactivateDevice(Guid id)
    {
        var result = await mediator.Send(new DeactivateAttendanceDeviceCommand(id));
        return result.Match(_ => NoContent(), Problem);
    }

    /// <summary>A punch from a registered device. Authenticated by the device key, not a user token.</summary>
    [HttpPost("punch")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimits.Device)]
    public async Task<IActionResult> Punch([FromHeader(Name = DeviceKeyHeader)] string? apiKey, [FromBody] DevicePunchForm form)
    {
        var result = await mediator.Send(new DevicePunchCommand(apiKey, form.EmployeeCode, form.PunchType, form.EventTime));
        return result.Match(Ok, Problem);
    }
}

/// <summary>One-time attendance data fixes (SuperAdmin).</summary>
[Route("api/Attendance/maintenance")]
[Authorize(Policy = Policies.PlatformAdmin)]
public class AttendanceMaintenanceController(ISender mediator) : APIBaseController
{
    /// <summary>
    /// ATT-18: converts old self punches stored in UTC to branch time. apply=false (default) is a
    /// dry run that only returns the per-branch report; apply=true backs the rows up and converts them.
    /// </summary>
    [HttpPost("utc-self-punch-fix")]
    public async Task<IActionResult> FixUtcSelfPunches([FromQuery] bool apply = false)
    {
        var result = await mediator.Send(new HrSystem.Application.Features.Attendance.Maintenance.FixUtcSelfPunchesCommand(apply));
        return result.Match(Ok, Problem);
    }
}
