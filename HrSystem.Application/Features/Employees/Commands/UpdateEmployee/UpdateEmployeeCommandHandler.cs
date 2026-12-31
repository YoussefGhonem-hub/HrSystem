using HrSystem.Application.Common.Security;
using HrSystem.Application.Features.Users.Common;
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
    private readonly IUserAccountService _accounts;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly RoleManager<ApplicationRole> _roleManager;
    private readonly IEmployeeStatusService _statusService;

    public UpdateEmployeeCommandHandler(
        ApplicationDbContext context,
        UserManager<ApplicationUser> userManager,
        RoleManager<ApplicationRole> roleManager,
        IEmployeeStatusService statusService,
        IUserAccountService accounts)
    {
        _accounts = accounts;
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

        // EMP-14: one rule for "may edit this record" (no self edit below the admins, no admin profiles).
        var editAccess = await EmployeeEditAuthorizationGuard.EnsureCanEditAsync(_context, employee.Id, employee.UserId, cancellationToken);
        if (editAccess.IsError)
        {
            return editAccess.Errors;
        }

        // SEC-08: status (terminate, suspend, reactivate) is HRManager and above, through status-profile.
        if (request.StatusId != employee.StatusId && !Actor.IsHrManagerOrAbove)
        {
            return Error.Forbidden("Employee.StatusChangeForbidden", "Only an HR manager or admin can change an employee's status.");
        }

        employee.FirstNameAr = request.FirstNameAr;
        employee.LastNameAr = request.LastNameAr;
        employee.FirstNameEn = request.FirstNameEn;
        employee.LastNameEn = request.LastNameEn;
        employee.PassportNumber = request.PassportNumber;
        employee.MaritalStatusId = request.MaritalStatusId;
        // EMP-10: only an actual e-mail change moves the account (an account already out of step is left alone).
        if (!string.Equals(employee.Email, request.Email, StringComparison.OrdinalIgnoreCase))
        {
            var accountEmail = await _accounts.FollowEmployeeEmailAsync(employee.UserId, request.Email, cancellationToken);
            if (accountEmail.IsError)
            {
                return accountEmail.Errors;
            }
        }
        employee.Email = request.Email;
        employee.PhoneNumber = request.PhoneNumber;
        employee.MobileNumber = request.MobileNumber;
        employee.AddressAr = request.AddressAr;
        employee.AddressEn = request.AddressEn;
        employee.City = request.City;
        employee.Country = request.Country;
        employee.DepartmentId = request.DepartmentId;
        employee.JobTitleId = request.JobTitleId;
        if (request.DirectManagerId != employee.DirectManagerId)
        {
            var managerCheck = await DirectManagerGuard.EnsureNoCycleAsync(_context, employee.Id, request.DirectManagerId, cancellationToken); // EMP-11
            if (managerCheck.IsError)
            {
                return managerCheck.Errors;
            }
        }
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

}
