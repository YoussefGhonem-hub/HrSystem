using ErrorOr;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Payroll.Common;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;

namespace HrSystem.Application.Features.Payroll.Queries.GetMyNetSalaryStatus;

/// <summary>
/// DEAD-13: kept only for app builds that still call <c>my-net-salary</c>. It is a projection of
/// <see cref="MySalaryPreview"/>, so it always equals <c>my-salary-breakdown</c>. Remove once no client calls it.
/// </summary>
public record GetMyNetSalaryStatusQuery(int? Year = null, int? Month = null)
    : IRequest<ErrorOr<GenericResponse<MyNetSalaryStatusDto>>>;

public class GetMyNetSalaryStatusQueryHandler : IRequestHandler<GetMyNetSalaryStatusQuery, ErrorOr<GenericResponse<MyNetSalaryStatusDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly IClock _clock;

    public GetMyNetSalaryStatusQueryHandler(ApplicationDbContext context, IClock clock)
    {
        _context = context;
        _clock = clock;
    }

    public async Task<ErrorOr<GenericResponse<MyNetSalaryStatusDto>>> Handle(
        GetMyNetSalaryStatusQuery request,
        CancellationToken cancellationToken)
    {
        var result = await MySalaryPreview.BuildAsync(_context, _clock, request.Year, request.Month, cancellationToken);
        if (result.IsError)
            return result.Errors;

        var b = result.Value;
        return GenericResponse<MyNetSalaryStatusDto>.SuccessResult(
            new MyNetSalaryStatusDto { Year = b.Year, Month = b.Month, NetSalary = b.NetSalary, IsPaid = b.IsPaid },
            "Net salary status retrieved successfully");
    }
}
