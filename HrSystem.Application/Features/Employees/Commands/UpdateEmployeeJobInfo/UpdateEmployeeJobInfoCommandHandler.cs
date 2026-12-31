using ErrorOr;
using HrSystem.Application.Common.Security;
using HrSystem.Application.Features.Employees.Commands.CreateEmployee;
using HrSystem.Application.Features.Employees.Queries.GetEmployeeById;
using HrSystem.Domain.Entities.Account;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.Extensions;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using HrSystem.Application.Features.Employees.Common;

namespace HrSystem.Application.Features.Employees.Commands.UpdateEmployeeJobInfo;

public class UpdateEmployeeJobInfoCommandHandler : IRequestHandler<UpdateEmployeeJobInfoCommand, ErrorOr<GenericResponse<EmployeeDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly RoleManager<ApplicationRole> _roleManager;

    public UpdateEmployeeJobInfoCommandHandler(
        ApplicationDbContext context,
        UserManager<ApplicationUser> userManager,
        RoleManager<ApplicationRole> roleManager)
    {
        _context = context;
        _userManager = userManager;
        _roleManager = roleManager;
    }

    public async Task<ErrorOr<GenericResponse<EmployeeDto>>> Handle(
        UpdateEmployeeJobInfoCommand request,
        CancellationToken cancellationToken)
    {
        string? temporaryPassword = null;

        var employee = await _context.Employees
            .FirstOrDefaultAsync(e => e.Id == request.EmployeeId, cancellationToken);

        if (employee is null)
        {
            return Error.NotFound(description: "Employee not found");
        }

        // EMP-14: one rule for "may edit this record" (no self edit below the admins, no admin profiles).
        var editAccess = await EmployeeEditAuthorizationGuard.EnsureCanEditAsync(_context, employee.Id, employee.UserId, cancellationToken);
        if (editAccess.IsError)
        {
            return editAccess.Errors;
        }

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
        employee.HiringDate = request.HiringDate;
        employee.ProbationPeriodMonths = request.ProbationPeriodMonths;
        employee.ProbationEndDate = request.HiringDate.AddMonths(request.ProbationPeriodMonths);
        // SEC-08: saving job info no longer resets the status to Active (it reactivated terminated and suspended
        // employees for any HR staff member). Status changes go through status-profile (HRManager and above).

        // SEC-09 / SEC-22: check a role change before anything is saved. The job-info tab sends roleId on every
        // save, so the role it already has is not a change.
        var roleChange = false;
        ApplicationRole? requestedRole = null;
        if (request.RoleId.HasValue && request.RoleId.Value != Guid.Empty)
        {
            requestedRole = await _roleManager.FindByIdAsync(request.RoleId.Value.ToString());
            if (requestedRole == null)
            {
                return Error.NotFound("Role.NotFound", "The specified role was not found");
            }

            var currentRoles = employee.UserId.HasValue
                ? await RoleAssignmentPolicy.GetUserRolesAsync(_context, employee.UserId.Value, cancellationToken)
                : new List<string>();
            roleChange = !(currentRoles.Count == 1 &&
                           string.Equals(currentRoles[0], requestedRole.Name, StringComparison.OrdinalIgnoreCase));
            if (roleChange)
            {
                var assignment = RoleAssignmentPolicy.EnsureCanAssign([requestedRole.Name!], employee.UserId, currentRoles);
                if (assignment.IsError)
                {
                    return assignment.Errors;
                }
            }
        }

        // EMP-12: the job info, the role change and a new account are written by one SaveChanges, so a failure
        // leaves nothing half-applied.
        if (roleChange && requestedRole is not null)
        {
            if (employee.UserId.HasValue)
            {
                // EMP-18: every branch role of the account is replaced, not only the employee's current branch.
                await EmployeeRoleAssignment.ReplaceAsync(
                    _context, employee.UserId.Value, employee.BranchId, [requestedRole.Name!], cancellationToken);
            }
            else
            {
                // Employee has no user account: create one. Identity e-mails are global (EMP-13).
                var normalizedEmail = _userManager.NormalizeEmail(employee.Email);
                var normalizedName = _userManager.NormalizeName(employee.Email);
                if (await _context.Users.AnyAsync(u => u.NormalizedEmail == normalizedEmail || u.NormalizedUserName == normalizedName, cancellationToken))
                {
                    return Error.Conflict("User.EmailExists", $"A user with email '{employee.Email}' already exists");
                }

                // D-10 / SEC-21: a random temporary password, returned once; never one derived from the National ID.
                temporaryPassword = Utils.GeneratePassword();

                var user = new ApplicationUser
                {
                    Id = Guid.NewGuid(),
                    UserName = employee.Email,
                    NormalizedUserName = normalizedName,
                    Email = employee.Email,
                    NormalizedEmail = normalizedEmail,
                    EmailConfirmed = true,
                    FullName = $"{employee.FirstNameEn} {employee.LastNameEn}".Trim(),
                    IsActive = true,
                    OrganizationId = employee.TenantId,
                    BranchId = employee.BranchId ?? request.BranchId,
                    EmployeeId = employee.Id,
                    MustChangePassword = true,
                    SecurityStamp = Guid.NewGuid().ToString("N").ToUpperInvariant(),
                    ConcurrencyStamp = Guid.NewGuid().ToString(),
                    LockoutEnabled = true
                };
                user.PasswordHash = _userManager.PasswordHasher.HashPassword(user, temporaryPassword);
                _context.Users.Add(user);
                employee.UserId = user.Id;

                await EmployeeRoleAssignment.ReplaceAsync(
                    _context, user.Id, employee.BranchId, [requestedRole.Name!], cancellationToken);
            }
        }

        await _context.SaveChangesAsync(cancellationToken);

        var dto = await EmployeeCommandHelper.BuildEmployeeDtoAsync(_context, employee.Id, cancellationToken);

        return new GenericResponse<EmployeeDto>
        {
            Success = true,
            Message = "Employee job info updated successfully",
            Data = dto with { TemporaryPassword = temporaryPassword }
        };
    }

}
