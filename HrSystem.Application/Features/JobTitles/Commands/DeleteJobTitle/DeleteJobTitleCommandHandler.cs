using ErrorOr;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.JobTitles.Commands.DeleteJobTitle;

public class DeleteJobTitleCommandHandler : IRequestHandler<DeleteJobTitleCommand, ErrorOr<GenericResponse>>
{
    private readonly ApplicationDbContext _context;
    private readonly HrSystem.Application.Features.Organizations.Common.IStructureRules _rules;

    public DeleteJobTitleCommandHandler(ApplicationDbContext context, HrSystem.Application.Features.Organizations.Common.IStructureRules rules)
    {
        _context = context;
        _rules = rules;
    }

    public async Task<ErrorOr<GenericResponse>> Handle(
        DeleteJobTitleCommand request,
        CancellationToken cancellationToken)
    {
        var jobTitle = await _context.JobTitles
            .FirstOrDefaultAsync(j => j.Id == request.Id, cancellationToken);

        if (jobTitle == null)
        {
            return Error.NotFound(description: "Job title not found");
        }

        if (await _rules.CanDeleteJobTitleAsync(jobTitle.Id, jobTitle.TitleEn, cancellationToken) is { } inUse)
            return inUse;

        _context.JobTitles.Remove(jobTitle);
        await _context.SaveChangesAsync(cancellationToken);

        return new GenericResponse
        {
            Success = true,
            Message = "Job title deleted successfully"
        };
    }
}
