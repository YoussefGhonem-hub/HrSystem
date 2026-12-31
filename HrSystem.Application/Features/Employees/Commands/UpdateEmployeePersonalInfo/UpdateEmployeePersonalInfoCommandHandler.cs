using ErrorOr;
using HrSystem.Application.Features.Users.Common;
using HrSystem.Application.Features.Employees.Commands.CreateEmployee;
using HrSystem.Application.Features.Employees.Queries.GetEmployeeById;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Employees.Commands.UpdateEmployeePersonalInfo;

public class UpdateEmployeePersonalInfoCommandHandler : IRequestHandler<UpdateEmployeePersonalInfoCommand, ErrorOr<GenericResponse<EmployeeDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly IUserAccountService _accounts;

    public UpdateEmployeePersonalInfoCommandHandler(ApplicationDbContext context,
        IUserAccountService accounts)
    {
        _accounts = accounts;
        _context = context;
    }

    public async Task<ErrorOr<GenericResponse<EmployeeDto>>> Handle(
        UpdateEmployeePersonalInfoCommand request,
        CancellationToken cancellationToken)
    {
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

        employee.FirstNameAr = request.FirstNameAr;
        employee.LastNameAr = request.LastNameAr;
        employee.FirstNameEn = request.FirstNameEn;
        employee.LastNameEn = request.LastNameEn;
        employee.NationalId = request.NationalId;
        employee.PassportNumber = request.PassportNumber;
        employee.DateOfBirth = request.DateOfBirth;
        employee.GenderId = request.GenderId;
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

        await _context.SaveChangesAsync(cancellationToken);

        var dto = await EmployeeCommandHelper.BuildEmployeeDtoAsync(_context, employee.Id, cancellationToken);

        return new GenericResponse<EmployeeDto>
        {
            Success = true,
            Message = "Employee personal info updated successfully",
            Data = dto
        };
    }

}
