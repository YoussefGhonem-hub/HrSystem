using ErrorOr;
using HrSystem.Application.Common.Security;
using HrSystem.Application.Features.Employees.Commands.CreateEmployee;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Employees.Queries.GetEmployeeById;

public class GetEmployeeByIdQueryHandler : IRequestHandler<GetEmployeeByIdQuery, ErrorOr<GenericResponse<EmployeeDto>>>
{
    private readonly ApplicationDbContext _context;

    public GetEmployeeByIdQueryHandler(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ErrorOr<GenericResponse<EmployeeDto>>> Handle(
        GetEmployeeByIdQuery request,
        CancellationToken cancellationToken)
    {
        var employee = await _context.Employees
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == request.Id, cancellationToken);

        // SEC-13/26: out-of-scope records look like missing ones.
        if (employee == null || !await EmployeeScope.CanViewAsync(_context, employee, cancellationToken))
        {
            return Error.NotFound(description: "Employee not found");
        }

        // Built by hand: the Mapster Employee -> EmployeeDto map threw (DateTimeOffset CreatedDate), so this endpoint always failed.
        var dto = await EmployeeCommandHelper.BuildEmployeeDtoAsync(_context, employee.Id, cancellationToken);
        if (!Actor.IsSelf(employee.Id) && !Actor.IsHrStaff)
        {
            dto = dto with { NationalId = string.Empty, PassportNumber = null, DateOfBirth = default };
        }

        return new GenericResponse<EmployeeDto>
        {
            Success = true,
            Data = dto
        };
    }
}
