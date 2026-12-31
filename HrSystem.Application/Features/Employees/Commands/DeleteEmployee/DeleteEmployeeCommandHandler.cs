using ErrorOr;
using HrSystem.Application.Features.Employees.Common;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Employees.Commands.DeleteEmployee;

public class DeleteEmployeeCommandHandler : IRequestHandler<DeleteEmployeeCommand, ErrorOr<GenericResponse>>
{
    private readonly ApplicationDbContext _context;
    private readonly IEmployeeStatusService _statusService;

    public DeleteEmployeeCommandHandler(ApplicationDbContext context, IEmployeeStatusService statusService)
    {
        _context = context;
        _statusService = statusService;
    }

    public async Task<ErrorOr<GenericResponse>> Handle(
        DeleteEmployeeCommand request,
        CancellationToken cancellationToken)
    {
        var employee = await _context.Employees
            .FirstOrDefaultAsync(e => e.Id == request.Id, cancellationToken);

        if (employee == null)
        {
            return Error.NotFound(description: "Employee not found");
        }

        // "Delete" ends the employment (the record stays for payroll and history): EMP-03 closes the account too.
        var changed = await _statusService.ChangeStatusAsync(
            employee, EmployeeStatusIds.Terminated, null, "Deleted by system administrator", cancellationToken);
        if (changed.IsError)
        {
            return changed.Errors;
        }

        await _context.SaveChangesAsync(cancellationToken);

        return new GenericResponse
        {
            Success = true,
            Message = "Employee deleted successfully"
        };
    }
}
