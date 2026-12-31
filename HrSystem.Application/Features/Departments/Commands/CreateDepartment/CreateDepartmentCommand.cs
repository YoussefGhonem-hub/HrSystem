using ErrorOr;
using HrSystem.Application.Features.Departments.Queries.GetDepartmentById;
using HrSystem.Domain.Entities.Employee;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Departments.Commands.CreateDepartment;

public record CreateDepartmentCommand(
    string NameAr,
    string NameEn,
    string? Description,
    Guid? ManagerId,
    Guid? ParentDepartmentId,
    Guid? BranchId,
    bool IsHrDepartment = false,
    string? Code = null, // 7.1: generated when empty
    int? SortOrder = null
) : IRequest<ErrorOr<GenericResponse<DepartmentDto>>>;

public class CreateDepartmentCommandHandler : IRequestHandler<CreateDepartmentCommand, ErrorOr<GenericResponse<DepartmentDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly HrSystem.Application.Features.Organizations.Common.IOrganizationEntitlements _entitlements;

    public CreateDepartmentCommandHandler(
        ApplicationDbContext context,
        HrSystem.Application.Features.Organizations.Common.IOrganizationEntitlements entitlements)
    {
        _context = context;
        _entitlements = entitlements;
    }

    public async Task<ErrorOr<GenericResponse<DepartmentDto>>> Handle(
        CreateDepartmentCommand request,
        CancellationToken cancellationToken)
    {
        // STR-02 / MT-06: the branch must be one of the caller's organization (the tenant filter hides the others).
        if (request.BranchId.HasValue && !await _context.Branches.AnyAsync(b => b.Id == request.BranchId.Value, cancellationToken))
        {
            return Error.NotFound("Branch.NotFound", "Branch not found");
        }

        // ORG-06: MaxDepartments of the plan.
        if (HrSystem.Shared.CurrentUser.CurrentUser.WriteOrganizationId is { } organizationId)
        {
            var slot = await _entitlements.EnsureDepartmentSlotAsync(organizationId, cancellationToken);
            if (slot.IsError)
                return slot.Errors;
        }

        var codes = await _context.Departments.Where(d => !d.IsDeleted).Select(d => d.Code).ToListAsync(cancellationToken);
        var code = string.IsNullOrWhiteSpace(request.Code)
            ? HrSystem.Application.Features.Organizations.Common.StructureRules.NextCode("DEPT", codes)
            : request.Code.Trim();
        if (!string.IsNullOrWhiteSpace(request.Code) && codes.Any(c => string.Equals(c, code, StringComparison.OrdinalIgnoreCase)))
            return Error.Conflict("Department.CodeExists", $"Department code '{code}' already exists");

        var department = new Department
        {
            Code = code,
            SortOrder = request.SortOrder ?? codes.Count + 1,
            NameAr = request.NameAr,
            NameEn = request.NameEn,
            Description = request.Description,
            ManagerId = request.ManagerId,
            ParentDepartmentId = request.ParentDepartmentId,
            BranchId = request.BranchId,
            IsHrDepartment = request.IsHrDepartment,
            TenantId = Guid.Empty
        };

        _context.Departments.Add(department);
        await _context.SaveChangesAsync(cancellationToken);

        var createdDepartment = await _context.Departments
            .Include(d => d.Manager)
            .Include(d => d.ParentDepartment)
            .Include(d => d.Branch)
            .Include(d => d.Employees)
            .FirstAsync(d => d.Id == department.Id, cancellationToken);

        var dto = new DepartmentDto
        {
            Id = createdDepartment.Id,
            NameAr = createdDepartment.NameAr,
            NameEn = createdDepartment.NameEn,
            Description = createdDepartment.Description,
            ManagerId = createdDepartment.ManagerId,
            ManagerName = createdDepartment.Manager?.FullNameEn,
            ParentDepartmentId = createdDepartment.ParentDepartmentId,
            ParentDepartmentName = createdDepartment.ParentDepartment?.NameEn,
            BranchId = createdDepartment.BranchId,
            BranchName = createdDepartment.Branch?.NameEn,
            IsHrDepartment = createdDepartment.IsHrDepartment,
            EmployeeCount = createdDepartment.Employees.Count
        };

        return new GenericResponse<DepartmentDto>
        {
            Success = true,
            Message = "Department created successfully",
            Data = dto
        };
    }
}
