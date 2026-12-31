using HrSystem.Application.Common.Security;
using ErrorOr;
using HrSystem.Domain.Entities.Account;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Users.Queries.GetAccountSettings;

/// <summary>
/// EMP-09: one meaning per route. <see cref="Target"/> says whether <see cref="Id"/> is a user id
/// (Users/{id}), an employee id (Employees/{id}) or ignored (Users/me, the caller's own account).
/// </summary>
public record GetAccountSettingsQuery(Guid Id, AccountSettingsTarget Target = AccountSettingsTarget.User)
    : IRequest<ErrorOr<GenericResponse<AccountSettingsDto>>>
{
    public static GetAccountSettingsQuery Me() => new(Guid.Empty, AccountSettingsTarget.Self);
}

public enum AccountSettingsTarget
{
    User,
    Employee,
    Self
}

public class GetAccountSettingsQueryHandler : IRequestHandler<GetAccountSettingsQuery, ErrorOr<GenericResponse<AccountSettingsDto>>>
{
    private readonly ApplicationDbContext _context;

    public GetAccountSettingsQueryHandler(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ErrorOr<GenericResponse<AccountSettingsDto>>> Handle(
        GetAccountSettingsQuery request,
        CancellationToken cancellationToken)
    {
        IQueryable<ApplicationUser> users;
        if (request.Target == AccountSettingsTarget.Self)
        {
            var me = CurrentUser.Id;
            if (!me.HasValue)
            {
                return Error.Unauthorized(description: "User context not found");
            }
            users = _context.Users.Where(u => u.Id == me.Value);
        }
        else
        {
            if (!CurrentUser.OrganizationId.HasValue)
            {
                return Error.Forbidden(description: "No organization context");
            }
            users = request.Target == AccountSettingsTarget.Employee
                ? _context.Users.InCallerScope().Where(u => u.EmployeeId == request.Id)
                : _context.Users.InCallerScope().Where(u => u.Id == request.Id);
        }

        var user = await users
            .Select(u => new AccountSettingsDto
            {
                Id = u.Id,
                UserName = u.UserName,
                AccountStatus = u.IsActive ? "Active" : "Inactive",
                IsActive = u.IsActive,
                WorkEmail = u.Email,
                LastLogin = u.LastLogin,
                FullName = u.FullName,
                EmployeeId = u.EmployeeId,
                EmployeeName = u.Employee != null ? u.Employee.FullNameEn : null
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (user == null)
        {
            return Error.NotFound(code: "User.NotFound", description: "User not found");
        }

        return new GenericResponse<AccountSettingsDto>
        {
            Success = true,
            Message = "Account settings retrieved",
            Data = user
        };
    }
}
