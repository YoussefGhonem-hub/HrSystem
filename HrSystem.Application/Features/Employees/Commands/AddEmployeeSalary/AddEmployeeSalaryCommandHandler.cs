using HrSystem.Application.Common.Security;
using ErrorOr;
using HrSystem.Application.Features.Employees.Commands;
using HrSystem.Application.Features.Employees.Queries.GetEmployeeSalaries;
using HrSystem.Domain.Entities.Payroll;
using HrSystem.Application.Features.Payroll.Common;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;
using System.Linq;

namespace HrSystem.Application.Features.Employees.Commands.AddEmployeeSalary;

public class AddEmployeeSalaryCommandHandler : IRequestHandler<AddEmployeeSalaryCommand, ErrorOr<GenericResponse<EmployeeSalaryDto>>>
{
    private readonly ApplicationDbContext _context;

    public AddEmployeeSalaryCommandHandler(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ErrorOr<GenericResponse<EmployeeSalaryDto>>> Handle(
        AddEmployeeSalaryCommand request,
        CancellationToken cancellationToken)
    {
        var employee = await _context.Employees
            .Include(e => e.Branch)
            .FirstOrDefaultAsync(e => e.Id == request.EmployeeId, cancellationToken);

        if (employee == null)
        {
            return Error.NotFound("Employee.NotFound", "Employee not found");
        }

        var editAccess = await EmployeeEditAuthorizationGuard.EnsureCanEditAsync(
            _context,
            employee.Id,
            employee.UserId,
            cancellationToken);
        if (editAccess.IsError)
        {
            return editAccess.Errors;
        }

        // SEC-05 / D-08: salaries are set by HRManager and above only, never by the employee themselves
        // (no "self allowed"); EmployeeEditAuthorizationGuard above refuses one's own record.
        if (!Actor.IsHrManagerOrAbove)
        {
            return Error.Forbidden("Salary.Unauthorized", "Not allowed to add employee salary");
        }

        var currency = employee.Branch?.Currency;
        if (string.IsNullOrWhiteSpace(currency) && employee.TenantId != Guid.Empty)
        {
            currency = await _context.Organizations
                .Where(o => o.Id == employee.TenantId)
                .Select(o => o.Currency)
                .FirstOrDefaultAsync(cancellationToken);
        }

        currency ??= "EGP";

        var currentSalary = await _context.Salaries
            .Include(s => s.Allowances)
            .Include(s => s.Deductions)
            .FirstOrDefaultAsync(s => !s.IsDeleted && s.EmployeeId == request.EmployeeId && s.IsCurrent, cancellationToken);

        var userId = CurrentUser.Id ?? Guid.Empty;
        Salary salary;
        if (currentSalary != null)
        {
            currentSalary.EndDate = request.EffectiveDate > currentSalary.EffectiveDate
                ? request.EffectiveDate.AddDays(-1)
                : request.EffectiveDate;

            // PAY-16: a raise keeps the allowances, deductions, insurance and bank details.
            salary = SalaryVersioning.CloneForNewVersion(currentSalary, request.BasicSalary, request.EffectiveDate, request.Notes, userId);
        }
        else
        {
            salary = new Salary
            {
                EmployeeId = request.EmployeeId,
                BasicSalary = request.BasicSalary,
                EffectiveDate = request.EffectiveDate,
                Notes = request.Notes,
                IsCurrent = true,
                Currency = currency,
                TenantId = employee.TenantId != Guid.Empty
                    ? employee.TenantId
                    : CurrentUser.OrganizationId ?? Guid.Empty,
                BranchId = employee.BranchId
            };
            salary.MarkAsCreated(userId);
        }

        _context.Salaries.Add(salary);
        var saved = await SalaryVersioning.SaveAsync(_context, currentSalary, cancellationToken);
        if (saved.IsError)
            return saved.Errors;

        var dto = new EmployeeSalaryDto
        {
            Id = salary.Id,
            EmployeeId = salary.EmployeeId,
            BasicSalary = salary.BasicSalary,
            EffectiveDate = salary.EffectiveDate,
            EndDate = salary.EndDate,
            Notes = salary.Notes,
            IsCurrent = salary.IsCurrent,
            Currency = salary.Currency,
            IncludeSocialInsurance = salary.IsSocialInsuranceEnabled,
            SocialInsuranceEmployeeRate = salary.SocialInsuranceEmployeeRate,
            SocialInsuranceEmployerRate = salary.SocialInsuranceEmployerRate,
            PaymentMethod = salary.PaymentMethod
        };

        return new GenericResponse<EmployeeSalaryDto>
        {
            Success = true,
            Message = "Employee salary added successfully",
            Data = dto
        };
    }
}
