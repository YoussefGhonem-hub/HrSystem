using HrSystem.Application.Common.Security;
using ErrorOr;
using HrSystem.Domain.Entities.Account;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Users.Commands.CreateUserWithBranchRoles;

public record CreateUserWithBranchRolesCommand(
    string Email,
    string FullName,
    string Password,
    string? UserName,
    Guid? OrganizationId,
    List<BranchRoleAssignment> BranchRoles
) : IRequest<ErrorOr<GenericResponse<UserWithBranchRolesDto>>>;

public record BranchRoleAssignment(Guid BranchId, List<Guid> RoleIds);

public record UserWithBranchRolesDto
{
    public Guid UserId { get; init; }
    public string Email { get; init; } = string.Empty;
    public Guid OrganizationId { get; init; }
    public List<UserBranchRoleDto> BranchRoles { get; init; } = new();
}

public record UserBranchRoleDto
{
    public Guid BranchId { get; init; }
    public string RoleName { get; init; } = string.Empty;
}

public class CreateUserWithBranchRolesCommandHandler : IRequestHandler<CreateUserWithBranchRolesCommand, ErrorOr<GenericResponse<UserWithBranchRolesDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly RoleManager<ApplicationRole> _roleManager;

    public CreateUserWithBranchRolesCommandHandler(
        ApplicationDbContext context,
        UserManager<ApplicationUser> userManager,
        RoleManager<ApplicationRole> roleManager)
    {
        _context = context;
        _userManager = userManager;
        _roleManager = roleManager;
    }

    public async Task<ErrorOr<GenericResponse<UserWithBranchRolesDto>>> Handle(
        CreateUserWithBranchRolesCommand request,
        CancellationToken cancellationToken)
    {
        // Only SuperAdmin picks the company; everyone else creates users in their own (SEC-22).
        if (request.OrganizationId.HasValue && request.OrganizationId != CurrentUser.OrganizationId && !CurrentUser.IsSuperAdmin)
        {
            return Error.Forbidden("User.OtherOrganization", "You cannot create users in another organization.");
        }

        var organizationId = request.OrganizationId ?? CurrentUser.OrganizationId;
        if (!organizationId.HasValue)
        {
            return Error.Validation("Organization.Required", "OrganizationId is required");
        }

        var orgExists = await _context.Organizations
            .AnyAsync(o => o.Id == organizationId.Value, cancellationToken);

        if (!orgExists)
        {
            return Error.NotFound("Organization.NotFound", "Organization not found");
        }

        var existingUser = await _userManager.FindByEmailAsync(request.Email);
        if (existingUser != null)
        {
            return Error.Conflict("User.EmailExists", "User email already exists");
        }

        if (request.BranchRoles == null || request.BranchRoles.Count == 0)
        {
            return Error.Validation("User.BranchRolesRequired", "At least one branch role assignment is required");
        }

        var branchIds = request.BranchRoles.Select(b => b.BranchId).Distinct().ToList();
        var validBranchIds = await _context.Branches
            .Where(b => b.OrganizationId == organizationId.Value && branchIds.Contains(b.Id))
            .Select(b => b.Id)
            .ToListAsync(cancellationToken);

        if (validBranchIds.Count != branchIds.Count)
        {
            return Error.Validation("Branch.Invalid", "One or more branches are invalid for this organization");
        }

        // MT-07: below OrganizationAdmin, accounts are created in the caller's own branch only.
        if (branchIds.Any(id => !BranchGuard.InScope(id)))
        {
            return Error.Forbidden("Branch.Forbidden", "You can only act on your own branch.");
        }

        // Resolve and validate role IDs to role names
        var resolvedRoleNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var assignment in request.BranchRoles)
        {
            if (assignment.RoleIds == null || assignment.RoleIds.Count == 0)
            {
                return Error.Validation("Role.Empty", "Each branch assignment must include at least one role ID");
            }

            foreach (var roleId in assignment.RoleIds)
            {
                var roleEntity = await _roleManager.FindByIdAsync(roleId.ToString());
                if (roleEntity == null)
                {
                    return Error.NotFound("Role.NotFound", $"Role not found for ID: {roleId}");
                }

                resolvedRoleNames.Add(roleEntity.Name!);
            }
        }

        // D-15: a privileged role needs a 12-character password (the user has no role yet when it is set).
        var minLength = PasswordPolicy.MinLengthFor(resolvedRoleNames);
        if (request.Password.Length < minLength)
            return Error.Validation("Password", PasswordPolicy.TooShortMessage(minLength));

        // SEC-09 / SEC-22: role hierarchy, never SuperAdmin.
        var roleCheck = RoleAssignmentPolicy.EnsureCanAssign(resolvedRoleNames, null, []);
        if (roleCheck.IsError)
        {
            return roleCheck.Errors;
        }

        var primaryBranchId = request.BranchRoles.FirstOrDefault()?.BranchId;
        var requiresBranchScope = resolvedRoleNames.Any(RoleNames.RequiresBranchScope);

        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = string.IsNullOrWhiteSpace(request.UserName) ? request.Email : request.UserName,
            Email = request.Email,
            EmailConfirmed = true,
            FullName = request.FullName,
            IsActive = true,
            OrganizationId = organizationId.Value,
            BranchId = requiresBranchScope ? primaryBranchId : null,
            CreatedDate = DateTimeOffset.UtcNow,
            // D-10 / SEC-21: the password HR typed is temporary; the user replaces it at the first login.
            MustChangePassword = true
        };

        var userBranchRoles = new List<UserBranchRole>();
        var strategy = _context.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await _context.Database.BeginTransactionAsync(cancellationToken);

            var createResult = await _userManager.CreateAsync(user, request.Password);
            if (!createResult.Succeeded)
            {
                throw new BusinessRuleException(string.Join("; ", createResult.Errors.Select(e => e.Description)));
            }

            foreach (var roleName in resolvedRoleNames)
            {
                var roleResult = await _userManager.AddToRoleAsync(user, roleName);
                if (!roleResult.Succeeded)
                {
                    throw new BusinessRuleException(string.Join("; ", roleResult.Errors.Select(e => e.Description)));
                }
            }

            foreach (var assignment in request.BranchRoles)
            {
                foreach (var roleId in assignment.RoleIds.Distinct())
                {
                    var roleEntity = await _roleManager.FindByIdAsync(roleId.ToString());
                    if (roleEntity == null)
                    {
                        throw new BusinessRuleException($"Role not found for ID: {roleId}");
                    }

                    userBranchRoles.Add(new UserBranchRole
                    {
                        UserId = user.Id,
                        BranchId = assignment.BranchId,
                        RoleName = roleEntity.Name!
                    });
                }
            }

            await _context.UserBranchRoles.AddRangeAsync(userBranchRoles, cancellationToken);
            await _context.SaveChangesAsync(cancellationToken);

            await tx.CommitAsync(cancellationToken);
        });

        var dto = new UserWithBranchRolesDto
        {
            UserId = user.Id,
            Email = user.Email ?? string.Empty,
            OrganizationId = organizationId.Value,
            BranchRoles = userBranchRoles.Select(x => new UserBranchRoleDto
            {
                BranchId = x.BranchId ?? Guid.Empty,
                RoleName = x.RoleName
            }).ToList()
        };

        return new GenericResponse<UserWithBranchRolesDto>
        {
            Success = true,
            Message = "User created successfully",
            Data = dto
        };
    }
}
