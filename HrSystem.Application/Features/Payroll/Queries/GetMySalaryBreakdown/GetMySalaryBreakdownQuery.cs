using ErrorOr;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Payroll.Common;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;

namespace HrSystem.Application.Features.Payroll.Queries.GetMySalaryBreakdown;

/// <summary>
/// The employee's salary for the current (or requested) month: earnings, deductions, totals and paid status.
/// From the month's payslips when they exist, otherwise a preview from the payroll calculator (PAY-11).
/// </summary>
public record GetMySalaryBreakdownQuery(int? Year = null, int? Month = null)
    : IRequest<ErrorOr<GenericResponse<SalaryBreakdownDto>>>;

public class GetMySalaryBreakdownQueryHandler : IRequestHandler<GetMySalaryBreakdownQuery, ErrorOr<GenericResponse<SalaryBreakdownDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly IClock _clock;

    public GetMySalaryBreakdownQueryHandler(ApplicationDbContext context, IClock clock)
    {
        _context = context;
        _clock = clock;
    }

    public async Task<ErrorOr<GenericResponse<SalaryBreakdownDto>>> Handle(
        GetMySalaryBreakdownQuery request,
        CancellationToken cancellationToken)
    {
        var result = await MySalaryPreview.BuildAsync(_context, _clock, request.Year, request.Month, cancellationToken);
        if (result.IsError)
            return result.Errors;

        return GenericResponse<SalaryBreakdownDto>.SuccessResult(result.Value, result.Value.IsPreview
            ? "Salary preview calculated with the payroll engine (no payslip yet)"
            : "Salary breakdown retrieved successfully");
    }
}
