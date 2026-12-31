using HrSystem.Application.Common.Security;
using ErrorOr;
using HrSystem.Application.Features.Employees.Queries.GetEmployeeById;
using HrSystem.Domain.Entities.Account;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using HrSystem.Application.Features.Employees.Common;

namespace HrSystem.Application.Features.Employees.Commands.UpdateEmployee;

public class UpdateEmployeeCommandHandler : IRequestHandler<UpdateEmployeeCommand, ErrorOr<GenericResponse<EmployeeDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly RoleManager<ApplicationRole> _roleManager;
    private readonly IEmployeeStatusService _statusService;

    public UpdateEmployeeCommandHandler(
        ApplicationDbContext context,
        UserManager<ApplicationUser> userManager,
        RoleManager<ApplicationRole> roleManager,
        IEmployeeStatusService statusService)
    {
        _context = context;
        _userManager = userManager;
        _roleManager = roleManager;
        _statusService = statusService;
    }

    public async Task<ErrorOr<GenericResponse<EmployeeDto>>> Handle(
        UpdateEmployeeCommand request,
        CancellationToken cancellationToken)
    {
        var employee = await _context.Employees
            .FirstOrDefaultAsync(e => e.Id == request.Id, cancellationToken);

        if (employee == null)
        {
            return Error.NotFound(description: "Employee not found");
        }

        var isSuperAdmin = CurrentUser.IsSuperAdmin;
        var isAdmin = isSuperAdmin || CurrentUser.Roles.Any(r =>
            r.Equals(RoleNames.OrganizationAdmin, StringComparison.OrdinalIgnoreCase));

        // Matrix: HR staff below the admins never edit their own record.
        if (!isAdmin && Actor.IsSelf(employee.Id))
        {
            return Error.Forbidden("Employee.SelfEditForbidden", "You cannot edit your own HR record.");
        }

        // SEC-08: status (terminate, suspend, reactivate) is HRManager and above, through status-profile.
        if (request.StatusId != employee.StatusId && !Actor.IsHrManagerOrAbove)
        {
            return Error.Forbidden("Employee.StatusChangeForbidden", "Only an HR manager or admin can change an employee's status.");
        }

        if (!isSuperAdmin && await IsAdminProfileAsync(employee.UserId, cancellationToken))
        {
            return Error.Forbidden("Employee.AdminProfileEditForbidden", "You are not allowed to edit admin profiles.");
        }

        employee.FirstNameAr = request.FirstNameAr;
        employee.LastNameAr = request.LastNameAr;
        employee.FirstNameEn = request.FirstNameEn;
        employee.LastNameEn = request.LastNameEn;
        employee.PassportNumber = request.PassportNumber;
        employee.MaritalStatusId = request.MaritalStatusId;
        employee.Email = request.Email;
        employee.PhoneNumber = request.PhoneNumber;
        employee.MobileNumber = request.MobileNumber;
        employee.AddressAr = request.AddressAr;
        employee.AddressEn = request.AddressEn;
        employee.City = request.City;
        employee.Country = request.Country;
        employee.DepartmentId = request.DepartmentId;
        employee.JobTitleId = request.JobTitleId;
        employee.DirectManagerId = request.DirectManagerId;
        await EmployeeBranchTransfer.ApplyAsync(_context, employee, request.BranchId, cancellationToken); // MT-14
        employee.ContractTypeId = request.ContractTypeId;

        // EMP-03: a status change from the edit form closes the account like status-profile does.
        if (request.StatusId != employee.StatusId)
        {
            var changed = await _statusService.ChangeStatusAsync(employee, request.StatusId, null, null, cancellationToken);
            if (changed.IsError)
            {
                return changed.Errors;
            }
        }

        await _context.SaveChangesAsync(cancellationToken);

        // RoleId is ignored here (SEC-04): roles change only through PUT employees/{id}/roles, which checks the
        // role hierarchy (SEC-09), and accounts are created only through POST users (no derived passwords, SEC-21).

        // Reload with navigation properties
        var updatedEmployee = await _context.Employees
            .Include(e => e.Department)
            .Include(e => e.JobTitle)
            .Include(e => e.DirectManager)
            .Include(e => e.Branch)
            .Include(e => e.Gender)
            .Include(e => e.MaritalStatus)
            .Include(e => e.ContractType)
            .Include(e => e.Status)
            .FirstAsync(e => e.Id == employee.Id, cancellationToken);

        var dto = new EmployeeDto
        {
            Id = updatedEmployee.Id,
            EmployeeCode = updatedEmployee.EmployeeCode,
            FirstNameAr = updatedEmployee.FirstNameAr,
            LastNameAr = updatedEmployee.LastNameAr,
            FirstNameEn = updatedEmployee.FirstNameEn,
            LastNameEn = updatedEmployee.LastNameEn,
            FullNameAr = updatedEmployee.FullNameAr,
            FullNameEn = updatedEmployee.FullNameEn,
            NationalId = updatedEmployee.NationalId,
            PassportNumber = updatedEmployee.PassportNumber,
            DateOfBirth = updatedEmployee.DateOfBirth,
            GenderId = updatedEmployee.GenderId,
            GenderNameEn = updatedEmployee.Gender?.NameEn,
            GenderNameAr = updatedEmployee.Gender?.NameAr,
            MaritalStatusId = updatedEmployee.MaritalStatusId,
            MaritalStatusNameEn = updatedEmployee.MaritalStatus?.NameEn,
            MaritalStatusNameAr = updatedEmployee.MaritalStatus?.NameAr,
            Email = updatedEmployee.Email,
            PhoneNumber = updatedEmployee.PhoneNumber,
            MobileNumber = updatedEmployee.MobileNumber,
            AddressAr = updatedEmployee.AddressAr,
            AddressEn = updatedEmployee.AddressEn,
            City = updatedEmployee.City,
            Country = updatedEmployee.Country,
            DepartmentId = updatedEmployee.DepartmentId,
            DepartmentNameEn = updatedEmployee.Department?.NameEn ?? string.Empty,
            DepartmentNameAr = updatedEmployee.Department?.NameAr ?? string.Empty,
            JobTitleId = updatedEmployee.JobTitleId,
            JobTitleEn = updatedEmployee.JobTitle?.TitleEn ?? string.Empty,
            JobTitleAr = updatedEmployee.JobTitle?.TitleAr ?? string.Empty,
            DirectManagerId = updatedEmployee.DirectManagerId,
            DirectManagerName = updatedEmployee.DirectManager?.FullNameEn,
            BranchId = updatedEmployee.BranchId,
            BranchName = updatedEmployee.Branch?.NameEn,
            ContractTypeId = updatedEmployee.ContractTypeId,
            ContractTypeNameEn = updatedEmployee.ContractType?.NameEn,
            ContractTypeNameAr = updatedEmployee.ContractType?.NameAr,
            HiringDate = updatedEmployee.HiringDate,
            ProbationPeriodMonths = updatedEmployee.ProbationPeriodMonths,
            ProbationEndDate = updatedEmployee.ProbationEndDate,
            StatusId = updatedEmployee.StatusId,
            StatusNameEn = updatedEmployee.Status?.NameEn,
            StatusNameAr = updatedEmployee.Status?.NameAr,
            CreatedDate = updatedEmployee.CreatedDate.DateTime
        };

        return new GenericResponse<EmployeeDto>
        {
            Success = true,
            Message = "Employee updated successfully",
            Data = dto
        };
    }

    private async Task<bool> IsAdminProfileAsync(Guid? userId, CancellationToken cancellationToken)
    {
        if (!userId.HasValue)
            return false;

        var roleNames = await _context.UserRoles
            .Where(ur => ur.UserId == userId.Value)
            .Join(_context.Roles,
                ur => ur.RoleId,
                role => role.Id,
                (_, role) => role.Name)
            .ToListAsync(cancellationToken);

        return roleNames.Any(name =>
            string.Equals(name, RoleNames.OrganizationAdmin, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, RoleNames.SuperAdmin, StringComparison.OrdinalIgnoreCase));
    }
}
