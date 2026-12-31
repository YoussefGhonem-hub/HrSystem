using ErrorOr;
using HrSystem.Application.Features.EmployeeRequests.Dtos;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using HrSystem.Application.Features.EmployeeRequests.Common;

namespace HrSystem.Application.Features.EmployeeRequests.Queries.GetBranchAvailableRequests;

public record GetBranchAvailableRequestsQuery(Guid BranchId, bool IncludeHidden = false)
    : IRequest<ErrorOr<GenericResponse<List<BranchRequestAvailabilityDto>>>>;

public class GetBranchAvailableRequestsQueryHandler
    : IRequestHandler<GetBranchAvailableRequestsQuery, ErrorOr<GenericResponse<List<BranchRequestAvailabilityDto>>>>
{
    private readonly ApplicationDbContext _context;

    public GetBranchAvailableRequestsQueryHandler(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ErrorOr<GenericResponse<List<BranchRequestAvailabilityDto>>>> Handle(
        GetBranchAvailableRequestsQuery request,
        CancellationToken cancellationToken)
    {
        // The branch must be one the caller can see (tenant filter); the builder then reads that branch's organization.
        if (!await _context.Branches.AnyAsync(b => b.Id == request.BranchId, cancellationToken))
            return Error.NotFound(description: "No request settings were found for the specified branch.");

        var dtos = await BranchRequestAvailabilityBuilder.BuildAsync(_context, request.BranchId, request.IncludeHidden, cancellationToken);
        if (dtos.Count == 0)
            return Error.NotFound(description: "No request settings were found for the specified branch.");

        return GenericResponse<List<BranchRequestAvailabilityDto>>.SuccessResult(dtos);
    }
}
