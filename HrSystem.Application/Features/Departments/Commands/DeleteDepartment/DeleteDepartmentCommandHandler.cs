using ErrorOr;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Departments.Commands.DeleteDepartment;

public class DeleteDepartmentCommandHandler : IRequestHandler<DeleteDepartmentCommand, ErrorOr<GenericResponse>>
{
    private readonly ApplicationDbContext _context;
    private readonly HrSystem.Application.Features.Organizations.Common.IStructureRules _rules;

    public DeleteDepartmentCommandHandler(ApplicationDbContext context, HrSystem.Application.Features.Organizations.Common.IStructureRules rules)
    {
        _context = context;
        _rules = rules;
    }

    public async Task<ErrorOr<GenericResponse>> Handle(
        DeleteDepartmentCommand request,
        CancellationToken cancellationToken)
    {
        var department = await _context.Departments
            .FirstOrDefaultAsync(d => d.Id == request.Id, cancellationToken);

        if (department == null)
        {
            return Error.NotFound(description: "Department not found");
        }

        // STR-04 / DATA-11: same rules as the structure save (employees, sub-departments, KPIs).
        if (await _rules.CanDeleteDepartmentAsync(department.Id, department.NameEn, new HashSet<Guid>(), cancellationToken) is { } inUse)
            return inUse;

        _context.Departments.Remove(department);
        await _context.SaveChangesAsync(cancellationToken);

        return new GenericResponse
        {
            Success = true,
            Message = "Department deleted successfully"
        };
    }
}
