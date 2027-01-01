using System;
using System.Collections.Generic;
using ErrorOr;
using HrSystem.Application.Features.Employees.Queries.GetEmployeeById;
using HrSystem.Shared.Common;
using MediatR;

namespace HrSystem.Application.Features.Employees.Commands.UpdateEmployeeAttendance;

/// <summary>ATT-09 (D-14): sets the employee's own shift, working days and grace, and turns the policy on or off.</summary>
public record UpdateEmployeeAttendanceCommand(
    Guid EmployeeId,
    bool IsActive,
    string? StartTime,
    string? EndTime,
    IReadOnlyList<string>? WorkDays,
    int? GracePeriodLateMinutes,
    int? GracePeriodEarlyLeaveMinutes
) : IRequest<ErrorOr<GenericResponse<EmployeeDto>>>;
