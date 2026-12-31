using ErrorOr;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Branches.Commands.DeleteBranch;

public class DeleteBranchCommandHandler : IRequestHandler<DeleteBranchCommand, ErrorOr<GenericResponse>>
{
    private readonly ApplicationDbContext _context;
    private readonly HrSystem.Application.Features.Organizations.Common.IStructureRules _rules;

    public DeleteBranchCommandHandler(ApplicationDbContext context, HrSystem.Application.Features.Organizations.Common.IStructureRules rules)
    {
        _context = context;
        _rules = rules;
    }

    public async Task<ErrorOr<GenericResponse>> Handle(
        DeleteBranchCommand request,
        CancellationToken cancellationToken)
    {
        var branch = await _context.Branches
            .FirstOrDefaultAsync(b => b.Id == request.Id, cancellationToken);

        if (branch == null)
        {
            return Error.NotFound(description: "Branch not found");
        }

        // STR-03: a branch with active employees stays; otherwise it is closed and soft-deleted.
        if (await _rules.CanDeleteBranchAsync(branch.Id, branch.NameEn, cancellationToken) is { } inUse)
            return inUse;

        branch.IsActive = false;
        branch.ClosingDate = DateTime.UtcNow;
        _context.Branches.Remove(branch); // soft delete (SaveChanges turns it into IsDeleted)

        await _context.SaveChangesAsync(cancellationToken);

        return new GenericResponse
        {
            Success = true,
            Message = "Branch deleted successfully"
        };
    }
}
