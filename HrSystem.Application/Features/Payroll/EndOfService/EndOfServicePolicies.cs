using ErrorOr;
using HrSystem.Domain.Entities.Payroll;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Payroll.EndOfService;

// D-06: an organization's end-of-service policies. HR reads them; only the organization admin changes them.

public class EndOfServicePolicyDto
{
    public Guid? Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public EndOfServiceTemplate TemplateCode { get; set; }
    public EndOfServiceWageBasis WageBasis { get; set; }
    public decimal DailyRateDivisor { get; set; }
    public int MinServiceDaysForEligibility { get; set; }
    public decimal? CapInMonthsOfWage { get; set; }
    public bool CountUnpaidSuspensionInService { get; set; }
    public bool ProrateFractionalYear { get; set; }
    public int PaymentDeadlineDays { get; set; }
    public bool IsActive { get; set; }
    public bool IsOrganizationDefault { get; set; }
    public bool RequiresLegalReview { get; set; }
    public List<EndOfServiceTier> Tiers { get; set; } = new();
    public List<EndOfServiceReductionRule> ReductionRules { get; set; } = new();
    public List<EndOfServiceReasonRule> ReasonRules { get; set; } = new();

    /// <summary>Branches that use this policy instead of the organization default.</summary>
    public List<Guid> BranchIds { get; set; } = new();

    public static EndOfServicePolicyDto From(EndOfServicePolicy p, IEnumerable<Guid>? branchIds = null) => new()
    {
        Id = p.Id == Guid.Empty ? null : p.Id,
        Name = p.Name,
        TemplateCode = p.TemplateCode,
        WageBasis = p.WageBasis,
        DailyRateDivisor = p.DailyRateDivisor,
        MinServiceDaysForEligibility = p.MinServiceDaysForEligibility,
        CapInMonthsOfWage = p.CapInMonthsOfWage,
        CountUnpaidSuspensionInService = p.CountUnpaidSuspensionInService,
        ProrateFractionalYear = p.ProrateFractionalYear,
        PaymentDeadlineDays = p.PaymentDeadlineDays,
        IsActive = p.IsActive,
        IsOrganizationDefault = p.IsOrganizationDefault,
        RequiresLegalReview = p.RequiresLegalReview,
        Tiers = p.Tiers.OrderBy(t => t.FromYears).ToList(),
        ReductionRules = p.ReductionRules.OrderBy(r => r.Reason).ThenBy(r => r.FromYears).ToList(),
        ReasonRules = p.ReasonRules.ToList(),
        BranchIds = branchIds?.ToList() ?? new()
    };
}

public record GetEndOfServiceTemplatesQuery : IRequest<ErrorOr<GenericResponse<List<EndOfServicePolicyDto>>>>;

public class GetEndOfServiceTemplatesQueryHandler
    : IRequestHandler<GetEndOfServiceTemplatesQuery, ErrorOr<GenericResponse<List<EndOfServicePolicyDto>>>>
{
    public Task<ErrorOr<GenericResponse<List<EndOfServicePolicyDto>>>> Handle(GetEndOfServiceTemplatesQuery request, CancellationToken ct)
    {
        var list = EndOfServiceTemplates.All
            .Select(t => EndOfServicePolicyDto.From(EndOfServiceTemplates.Create(t, Guid.Empty)))
            .ToList();
        return Task.FromResult<ErrorOr<GenericResponse<List<EndOfServicePolicyDto>>>>(
            GenericResponse<List<EndOfServicePolicyDto>>.SuccessResult(list, "End-of-service templates"));
    }
}

public record GetEndOfServicePoliciesQuery : IRequest<ErrorOr<GenericResponse<List<EndOfServicePolicyDto>>>>;

public class GetEndOfServicePoliciesQueryHandler(ApplicationDbContext context)
    : IRequestHandler<GetEndOfServicePoliciesQuery, ErrorOr<GenericResponse<List<EndOfServicePolicyDto>>>>
{
    public async Task<ErrorOr<GenericResponse<List<EndOfServicePolicyDto>>>> Handle(GetEndOfServicePoliciesQuery request, CancellationToken ct)
    {
        var policies = await context.EndOfServicePolicies.AsNoTracking()
            .Where(p => !p.IsDeleted)
            .OrderByDescending(p => p.IsOrganizationDefault).ThenBy(p => p.Name)
            .ToListAsync(ct);
        var branches = await context.Branches.AsNoTracking()
            .Where(b => !b.IsDeleted && b.EndOfServicePolicyId != null)
            .Select(b => new { b.Id, PolicyId = b.EndOfServicePolicyId!.Value })
            .ToListAsync(ct);

        var list = policies
            .Select(p => EndOfServicePolicyDto.From(p, branches.Where(b => b.PolicyId == p.Id).Select(b => b.Id)))
            .ToList();
        return GenericResponse<List<EndOfServicePolicyDto>>.SuccessResult(list, "End-of-service policies");
    }
}

/// <summary>Copies a template into a new policy of the caller's organization.</summary>
public record CreateEndOfServicePolicyCommand(EndOfServiceTemplate Template, string? Name, bool IsOrganizationDefault)
    : IRequest<ErrorOr<GenericResponse<EndOfServicePolicyDto>>>;

public class CreateEndOfServicePolicyCommandHandler(ApplicationDbContext context)
    : IRequestHandler<CreateEndOfServicePolicyCommand, ErrorOr<GenericResponse<EndOfServicePolicyDto>>>
{
    public async Task<ErrorOr<GenericResponse<EndOfServicePolicyDto>>> Handle(CreateEndOfServicePolicyCommand request, CancellationToken ct)
    {
        if (CurrentUser.OrganizationId is not { } tenantId || tenantId == Guid.Empty)
            return Error.Forbidden("EndOfService.NoOrganization", "No organization context.");
        if (!Enum.IsDefined(request.Template))
            return Error.Validation("EndOfService.Template", "Unknown template.");

        var policy = EndOfServiceTemplates.Create(request.Template, tenantId, string.IsNullOrWhiteSpace(request.Name) ? null : request.Name.Trim());
        if (await context.EndOfServicePolicies.AnyAsync(p => !p.IsDeleted && p.Name == policy.Name, ct))
            return Error.Conflict("EndOfService.DuplicateName", "A policy with this name already exists.");
        if (request.IsOrganizationDefault && policy.RequiresLegalReview)
            return Error.Conflict("EndOfService.LegalReviewRequired",
                "This template needs a legal review before it can be used, so it cannot be the default.");

        var strategy = context.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await context.Database.BeginTransactionAsync(ct);
            if (request.IsOrganizationDefault)
                await EndOfServicePolicyRules.ClearDefaultAsync(context, null, ct);
            policy.IsOrganizationDefault = request.IsOrganizationDefault;
            context.EndOfServicePolicies.Add(policy);
            await context.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        });

        return GenericResponse<EndOfServicePolicyDto>.SuccessResult(EndOfServicePolicyDto.From(policy), "End-of-service policy created");
    }
}

public record UpdateEndOfServicePolicyCommand(Guid Id, EndOfServicePolicyDto Policy)
    : IRequest<ErrorOr<GenericResponse<EndOfServicePolicyDto>>>;

public class UpdateEndOfServicePolicyCommandHandler(ApplicationDbContext context)
    : IRequestHandler<UpdateEndOfServicePolicyCommand, ErrorOr<GenericResponse<EndOfServicePolicyDto>>>
{
    public async Task<ErrorOr<GenericResponse<EndOfServicePolicyDto>>> Handle(UpdateEndOfServicePolicyCommand request, CancellationToken ct)
    {
        var policy = await context.EndOfServicePolicies.FirstOrDefaultAsync(p => p.Id == request.Id && !p.IsDeleted, ct);
        if (policy is null)
            return Error.NotFound("EndOfService.NotFound", "End-of-service policy not found.");

        var dto = request.Policy;
        var errors = EndOfServicePolicyRules.Validate(dto).ToList();
        if (errors.Count > 0)
            return errors;

        // The legal-review lock is not editable here: it is cleared only after the review (owner decision).
        if (policy.RequiresLegalReview && (dto.IsActive || dto.IsOrganizationDefault))
            return Error.Conflict("EndOfService.LegalReviewRequired",
                "This policy needs a legal review before it can be activated.");

        var name = dto.Name.Trim();
        if (await context.EndOfServicePolicies.AnyAsync(p => !p.IsDeleted && p.Id != policy.Id && p.Name == name, ct))
            return Error.Conflict("EndOfService.DuplicateName", "A policy with this name already exists.");

        var strategy = context.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await context.Database.BeginTransactionAsync(ct);
            if (dto.IsOrganizationDefault && !policy.IsOrganizationDefault)
                await EndOfServicePolicyRules.ClearDefaultAsync(context, policy.Id, ct);

            policy.Name = name;
            policy.WageBasis = dto.WageBasis;
            policy.DailyRateDivisor = dto.DailyRateDivisor;
            policy.MinServiceDaysForEligibility = dto.MinServiceDaysForEligibility;
            policy.CapInMonthsOfWage = dto.CapInMonthsOfWage;
            policy.CountUnpaidSuspensionInService = dto.CountUnpaidSuspensionInService;
            policy.ProrateFractionalYear = dto.ProrateFractionalYear;
            policy.PaymentDeadlineDays = dto.PaymentDeadlineDays;
            policy.IsActive = dto.IsActive;
            policy.IsOrganizationDefault = dto.IsOrganizationDefault;
            policy.Tiers = dto.Tiers.OrderBy(t => t.FromYears)
                .Select(t => new EndOfServiceTier { FromYears = t.FromYears, ToYears = t.ToYears, WageDaysPerYear = t.WageDaysPerYear }).ToList();
            policy.ReductionRules = dto.ReductionRules
                .Select(r => new EndOfServiceReductionRule { Reason = r.Reason, FromYears = r.FromYears, ToYears = r.ToYears, Percent = r.Percent }).ToList();
            policy.ReasonRules = dto.ReasonRules
                .Select(r => new EndOfServiceReasonRule { Reason = r.Reason, Outcome = r.Outcome }).ToList();
            policy.ModifiedDate = DateTimeOffset.UtcNow;

            await context.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        });

        return GenericResponse<EndOfServicePolicyDto>.SuccessResult(EndOfServicePolicyDto.From(policy), "End-of-service policy saved");
    }
}

public record DeleteEndOfServicePolicyCommand(Guid Id) : IRequest<ErrorOr<GenericResponse>>;

public class DeleteEndOfServicePolicyCommandHandler(ApplicationDbContext context)
    : IRequestHandler<DeleteEndOfServicePolicyCommand, ErrorOr<GenericResponse>>
{
    public async Task<ErrorOr<GenericResponse>> Handle(DeleteEndOfServicePolicyCommand request, CancellationToken ct)
    {
        var policy = await context.EndOfServicePolicies.FirstOrDefaultAsync(p => p.Id == request.Id && !p.IsDeleted, ct);
        if (policy is null)
            return Error.NotFound("EndOfService.NotFound", "End-of-service policy not found.");
        if (await context.Branches.AnyAsync(b => !b.IsDeleted && b.EndOfServicePolicyId == policy.Id, ct))
            return Error.Conflict("EndOfService.InUse", "Branches use this policy. Assign them another policy first.");

        policy.IsDeleted = true;
        policy.DeletedDate = DateTimeOffset.UtcNow;
        policy.DeletedBy = CurrentUser.Id;
        policy.IsOrganizationDefault = false;
        await context.SaveChangesAsync(ct);
        return GenericResponse.SuccessResult("End-of-service policy deleted");
    }
}

/// <summary>Gives a branch its own policy (for a branch in another country); null returns it to the organization default.</summary>
public record SetBranchEndOfServicePolicyCommand(Guid BranchId, Guid? PolicyId) : IRequest<ErrorOr<GenericResponse>>;

public class SetBranchEndOfServicePolicyCommandHandler(ApplicationDbContext context)
    : IRequestHandler<SetBranchEndOfServicePolicyCommand, ErrorOr<GenericResponse>>
{
    public async Task<ErrorOr<GenericResponse>> Handle(SetBranchEndOfServicePolicyCommand request, CancellationToken ct)
    {
        var branch = await context.Branches.FirstOrDefaultAsync(b => b.Id == request.BranchId && !b.IsDeleted, ct);
        if (branch is null)
            return Error.NotFound("Branch.NotFound", "Branch not found.");

        if (request.PolicyId is { } policyId)
        {
            var policy = await context.EndOfServicePolicies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == policyId && !p.IsDeleted, ct);
            if (policy is null)
                return Error.NotFound("EndOfService.NotFound", "End-of-service policy not found.");
            if (policy.RequiresLegalReview)
                return Error.Conflict("EndOfService.LegalReviewRequired", "This policy needs a legal review before it can be used.");
        }

        branch.EndOfServicePolicyId = request.PolicyId;
        await context.SaveChangesAsync(ct);
        return GenericResponse.SuccessResult("Branch end-of-service policy saved");
    }
}

public static class EndOfServicePolicyRules
{
    public static async Task ClearDefaultAsync(ApplicationDbContext context, Guid? except, CancellationToken ct)
    {
        await context.EndOfServicePolicies
            .Where(p => !p.IsDeleted && p.IsOrganizationDefault && p.Id != except)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsOrganizationDefault, false), ct);
    }

    public static IEnumerable<Error> Validate(EndOfServicePolicyDto p)
    {
        if (string.IsNullOrWhiteSpace(p.Name) || p.Name.Trim().Length > 200)
            yield return Error.Validation("EndOfService.Name", "A name of up to 200 characters is required.");
        if (!Enum.IsDefined(p.WageBasis))
            yield return Error.Validation("EndOfService.WageBasis", "Unknown wage basis.");
        if (p.DailyRateDivisor is < 1 or > 366)
            yield return Error.Validation("EndOfService.Divisor", "The daily rate divisor must be between 1 and 366.");
        if (p.MinServiceDaysForEligibility < 0)
            yield return Error.Validation("EndOfService.MinService", "The minimum service cannot be negative.");
        if (p.CapInMonthsOfWage is <= 0)
            yield return Error.Validation("EndOfService.Cap", "The cap must be positive (or empty for no cap).");
        if (p.PaymentDeadlineDays is < 0 or > 365)
            yield return Error.Validation("EndOfService.Deadline", "The payment deadline must be between 0 and 365 days.");

        var tiers = p.Tiers.OrderBy(t => t.FromYears).ToList();
        if (tiers.Count == 0)
            yield return Error.Validation("EndOfService.NoTiers", "At least one tier is required.");
        else
        {
            if (tiers[0].FromYears != 0)
                yield return Error.Validation("EndOfService.FirstTier", "The first tier must start at 0 years.");
            for (var i = 0; i < tiers.Count; i++)
            {
                var t = tiers[i];
                var last = i == tiers.Count - 1;
                if (t.WageDaysPerYear is < 0 or > 366)
                    yield return Error.Validation("EndOfService.TierDays", $"Tier {i + 1}: days per year must be between 0 and 366.");
                if (last && t.ToYears.HasValue)
                    yield return Error.Validation("EndOfService.LastTier", "The last tier must be open-ended.");
                if (!last && (!t.ToYears.HasValue || t.ToYears.Value <= t.FromYears || tiers[i + 1].FromYears != t.ToYears.Value))
                    yield return Error.Validation("EndOfService.TierGap", $"Tier {i + 2} must start where tier {i + 1} ends.");
            }
        }

        foreach (var r in p.ReductionRules)
        {
            if (r.Percent is < 0 or > 100)
                yield return Error.Validation("EndOfService.Percent", "Reduction percentages must be between 0 and 100.");
            if (r.FromYears < 0 || (r.ToYears.HasValue && r.ToYears.Value <= r.FromYears))
                yield return Error.Validation("EndOfService.ReductionRange", "A reduction range must end after it starts.");
        }

        if (p.ReasonRules.GroupBy(r => r.Reason).Any(g => g.Count() > 1))
            yield return Error.Validation("EndOfService.DuplicateReason", "Each reason can have one rule only.");
    }
}
