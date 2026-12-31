using ErrorOr;
using HrSystem.Application.Features.Departments.Queries.GetDepartmentById;
using HrSystem.Shared.Common;
using MediatR;

namespace HrSystem.Application.Features.Departments.Commands.UpdateDepartment;

public record UpdateDepartmentCommand(
    Guid Id,
    string NameAr,
    string NameEn,
    string? Description,
    Guid? ManagerId,
    Guid? ParentDepartmentId,
    Guid? BranchId,
    bool? IsHrDepartment = null
) : IRequest<ErrorOr<GenericResponse<DepartmentDto>>>;
