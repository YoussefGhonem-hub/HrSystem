using ErrorOr;
using HrSystem.Application.Common.Extensions;
using HrSystem.Application.Common.Security;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Lookups.Queries.GetEmployeesLookup;

/// <summary>
/// The employees the caller may act on (P11): the branch scope and <see cref="EmployeeScope"/> as for every employee read,
/// so an HR user sees their branch and a department manager their team. <paramref name="BranchId"/> narrows it further.
/// BUG-15: <paramref name="EmployedOn"/> keeps only the employees working that day (joined by then, last working day
/// not before it), for screens that record a day. Without it the list is unchanged (filters of old records need leavers).
/// </summary>
public record GetEmployeesLookupQuery(Guid? BranchId = null, DateTime? EmployedOn = null) : IRequest<ErrorOr<GenericResponse<List<EmployeeLookupDto>>>>;

public class GetEmployeesLookupQueryHandler : IRequestHandler<GetEmployeesLookupQuery, ErrorOr<GenericResponse<List<EmployeeLookupDto>>>>
{
    private readonly ApplicationDbContext _context;

    public GetEmployeesLookupQueryHandler(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ErrorOr<GenericResponse<List<EmployeeLookupDto>>>> Handle(GetEmployeesLookupQuery request, CancellationToken cancellationToken)
    {
        var scoped = await EmployeeScope.ApplyAsync(_context.Employees.ApplyBranchScope(), _context, cancellationToken);
        if (request.BranchId.HasValue)
            scoped = scoped.Where(e => e.BranchId == request.BranchId);
        if (request.EmployedOn is { } day)
        {
            var date = day.Date;
            scoped = scoped.Where(e => (e.HiringDate == null || e.HiringDate.Value.Date <= date)
                && (e.TerminationDate == null || e.TerminationDate.Value.Date >= date));
        }

        var employees = await scoped
            .WhereNotDeleted()
            .OrderBy(e => e.FirstNameEn)
            .ThenBy(e => e.LastNameEn)
            .Select(e => new EmployeeLookupDto
            {
                Id = e.Id,
                FullNameEn = e.FirstNameEn + " " + e.LastNameEn,
                FullNameAr = e.FirstNameAr + " " + e.LastNameAr,
                EmployeeCode = e.EmployeeCode
            })
            .ToListAsync(cancellationToken);

        return new GenericResponse<List<EmployeeLookupDto>>
        {
            Success = true,
            Message = "Employees retrieved successfully",
            Data = employees
        };
    }
}
