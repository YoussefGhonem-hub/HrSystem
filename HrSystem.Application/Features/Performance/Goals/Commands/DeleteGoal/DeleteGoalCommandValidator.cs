using FluentValidation;
using HrSystem.Infrustructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Performance.Goals.Commands.DeleteGoal;

public class DeleteGoalCommandValidator : AbstractValidator<DeleteGoalCommand>
{
    private readonly ApplicationDbContext _context;

    public DeleteGoalCommandValidator(ApplicationDbContext context)
    {
        _context = context;

        // A missing goal (or one of another organization or branch) is the handler's 404, like every other delete.
        RuleFor(x => x.Id)
            .NotEmpty().WithMessage("Goal ID is required");
    }
}
