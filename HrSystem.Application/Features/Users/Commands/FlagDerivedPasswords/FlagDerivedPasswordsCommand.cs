using ErrorOr;
using HrSystem.Domain.Entities.Account;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Users.Commands.FlagDerivedPasswords;

/// <summary>
/// SEC-21: accounts created before P1 got the password "Hr@" + the first 6 characters of the National ID + "Xx1",
/// which anyone who knows the National ID can work out. This marks every account still holding it as
/// MustChangePassword, so the owner has to replace it at the next login. Platform admin only; safe to run again.
/// </summary>
public record FlagDerivedPasswordsCommand : IRequest<ErrorOr<GenericResponse<FlagDerivedPasswordsResult>>>;

public record FlagDerivedPasswordsResult(int Checked, int Flagged);

public class FlagDerivedPasswordsCommandHandler
    : IRequestHandler<FlagDerivedPasswordsCommand, ErrorOr<GenericResponse<FlagDerivedPasswordsResult>>>
{
    private readonly ApplicationDbContext _context;
    private readonly UserManager<ApplicationUser> _userManager;

    public FlagDerivedPasswordsCommandHandler(ApplicationDbContext context, UserManager<ApplicationUser> userManager)
    {
        _context = context;
        _userManager = userManager;
    }

    /// <summary>The pre-P1 default password of an account linked to an employee.</summary>
    public static string DerivedPassword(string nationalId) => $"Hr@{nationalId[..Math.Min(6, nationalId.Length)]}Xx1";

    public async Task<ErrorOr<GenericResponse<FlagDerivedPasswordsResult>>> Handle(
        FlagDerivedPasswordsCommand request, CancellationToken cancellationToken)
    {
        // Every query ignores the tenant filters explicitly: this platform-wide job runs for SuperAdmin only,
        // and CurrentUser.BypassScopeFilters is reserved for seeding and fixtures, never set inside a request.
        var candidates = await _context.Users
            .IgnoreQueryFilters()
            .Where(u => !u.MustChangePassword && u.EmployeeId != null && u.PasswordHash != null)
            .Join(_context.Employees.IgnoreQueryFilters(), u => u.EmployeeId, e => e.Id,
                (u, e) => new { u.Id, e.NationalId })
            .Where(x => x.NationalId != null && x.NationalId != "")
            .ToListAsync(cancellationToken);

        var flagged = 0;
        foreach (var candidate in candidates)
        {
            var user = await _context.Users.IgnoreQueryFilters()
                .FirstAsync(u => u.Id == candidate.Id, cancellationToken);
            if (!await _userManager.CheckPasswordAsync(user, DerivedPassword(candidate.NationalId)))
            {
                continue;
            }

            user.MustChangePassword = true;
            user.ModifiedDate = DateTimeOffset.UtcNow;
            user.ModifiedBy = CurrentUser.Id;
            flagged++;
        }

        await _context.SaveChangesAsync(cancellationToken);

        return GenericResponse<FlagDerivedPasswordsResult>.SuccessResult(
            new FlagDerivedPasswordsResult(candidates.Count, flagged),
            $"{flagged} of {candidates.Count} accounts still had the derived default password and must change it.");
    }
}
