using ErrorOr;
using FluentValidation;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.RequestSettings;

/// <summary>D-02: one of the 8 system request types as the caller's organization has it set up.</summary>
public sealed record TenantRequestTypeSettingDto(
    Guid RequestTypeId,
    string Code,
    string NameAr,
    string NameEn,
    string? DisplayNameAr,
    string? DisplayNameEn,
    bool IsEnabled,
    bool RequiresManagerApproval,
    bool RequireAttachment,
    int SortOrder,
    bool IsCustomized);

public sealed record TenantRequestTypeSettingInput(
    Guid RequestTypeId,
    bool IsEnabled,
    bool RequiresManagerApproval,
    bool RequireAttachment,
    string? DisplayNameAr,
    string? DisplayNameEn,
    int SortOrder);

/// <summary>Reads and resolves an organization's request type settings; a type with no row keeps its defaults.</summary>
public static class TenantRequestTypeSettings
{
    public static readonly Error OrganizationRequired =
        Error.Validation("RequestSettings.OrganizationRequired", "Select an organization first.");

    /// <summary>The settings of every active request type for one organization, defaults filled in.</summary>
    public static async Task<List<TenantRequestTypeSettingDto>> ForOrganizationAsync(
        ApplicationDbContext context, Guid organizationId, CancellationToken cancellationToken)
    {
        var types = await context.RequestTypes.AsNoTracking()
            .Where(t => t.IsActive)
            .OrderBy(t => t.SortOrder)
            .ToListAsync(cancellationToken);

        // Read by TenantId explicitly: a SuperAdmin acting for a selected organization reads only that one.
        var rows = await context.TenantRequestTypeSettings.AsNoTracking()
            .Where(s => s.TenantId == organizationId)
            .ToDictionaryAsync(s => s.RequestTypeId, cancellationToken);

        return types
            .Select(t => rows.TryGetValue(t.Id, out var s)
                ? new TenantRequestTypeSettingDto(t.Id, t.Code, t.NameAr, t.NameEn, s.DisplayNameAr, s.DisplayNameEn,
                    s.IsEnabled, s.RequiresManagerApproval, s.RequireAttachment, s.SortOrder, true)
                : Default(t))
            .OrderBy(s => s.SortOrder)
            .ThenBy(s => s.NameEn)
            .ToList();
    }

    public static TenantRequestTypeSettingDto Default(RequestType type) => new(
        type.Id, type.Code, type.NameAr, type.NameEn, null, null,
        IsEnabled: true, RequiresManagerApproval: true, RequireAttachment: type.RequireAttachment,
        SortOrder: type.SortOrder, IsCustomized: false);
}

#region Get
public sealed record GetTenantRequestTypeSettingsQuery : IRequest<ErrorOr<GenericResponse<List<TenantRequestTypeSettingDto>>>>;

public sealed class GetTenantRequestTypeSettingsQueryHandler
    : IRequestHandler<GetTenantRequestTypeSettingsQuery, ErrorOr<GenericResponse<List<TenantRequestTypeSettingDto>>>>
{
    private readonly ApplicationDbContext _context;

    public GetTenantRequestTypeSettingsQueryHandler(ApplicationDbContext context) => _context = context;

    public async Task<ErrorOr<GenericResponse<List<TenantRequestTypeSettingDto>>>> Handle(
        GetTenantRequestTypeSettingsQuery request, CancellationToken cancellationToken)
    {
        if (CurrentUser.WriteOrganizationId is not { } organizationId)
            return TenantRequestTypeSettings.OrganizationRequired;

        var settings = await TenantRequestTypeSettings.ForOrganizationAsync(_context, organizationId, cancellationToken);
        return GenericResponse<List<TenantRequestTypeSettingDto>>.SuccessResult(settings);
    }
}
#endregion

#region Update
public sealed record UpdateTenantRequestTypeSettingsCommand(List<TenantRequestTypeSettingInput> Types)
    : IRequest<ErrorOr<GenericResponse<List<TenantRequestTypeSettingDto>>>>;

public sealed class UpdateTenantRequestTypeSettingsCommandValidator : AbstractValidator<UpdateTenantRequestTypeSettingsCommand>
{
    public UpdateTenantRequestTypeSettingsCommandValidator()
    {
        RuleFor(x => x.Types).NotNull();
        RuleFor(x => x.Types)
            .Must(t => t.Select(i => i.RequestTypeId).Distinct().Count() == t.Count)
            .When(x => x.Types != null)
            .WithMessage("Each request type may appear once.");
        RuleForEach(x => x.Types).ChildRules(item =>
        {
            item.RuleFor(i => i.RequestTypeId).NotEmpty();
            item.RuleFor(i => i.DisplayNameAr).MaximumLength(200);
            item.RuleFor(i => i.DisplayNameEn).MaximumLength(200);
            item.RuleFor(i => i.SortOrder).GreaterThanOrEqualTo(0);
        });
    }
}

public sealed class UpdateTenantRequestTypeSettingsCommandHandler
    : IRequestHandler<UpdateTenantRequestTypeSettingsCommand, ErrorOr<GenericResponse<List<TenantRequestTypeSettingDto>>>>
{
    private readonly ApplicationDbContext _context;

    public UpdateTenantRequestTypeSettingsCommandHandler(ApplicationDbContext context) => _context = context;

    public async Task<ErrorOr<GenericResponse<List<TenantRequestTypeSettingDto>>>> Handle(
        UpdateTenantRequestTypeSettingsCommand request, CancellationToken cancellationToken)
    {
        if (CurrentUser.WriteOrganizationId is not { } organizationId)
            return TenantRequestTypeSettings.OrganizationRequired;

        var ids = request.Types.Select(t => t.RequestTypeId).ToList();
        var known = await _context.RequestTypes.Where(t => ids.Contains(t.Id)).Select(t => t.Id).ToListAsync(cancellationToken);
        if (known.Count != ids.Count)
            return Error.Validation("RequestSettings.UnknownRequestType", "A request type in the list does not exist.");

        var rows = await _context.TenantRequestTypeSettings
            .Where(s => s.TenantId == organizationId && ids.Contains(s.RequestTypeId))
            .ToDictionaryAsync(s => s.RequestTypeId, cancellationToken);

        foreach (var input in request.Types)
        {
            if (!rows.TryGetValue(input.RequestTypeId, out var row))
            {
                row = new TenantRequestTypeSetting { RequestTypeId = input.RequestTypeId, TenantId = organizationId };
                _context.TenantRequestTypeSettings.Add(row);
            }

            row.IsEnabled = input.IsEnabled;
            row.RequiresManagerApproval = input.RequiresManagerApproval;
            row.RequireAttachment = input.RequireAttachment;
            row.DisplayNameAr = string.IsNullOrWhiteSpace(input.DisplayNameAr) ? null : input.DisplayNameAr.Trim();
            row.DisplayNameEn = string.IsNullOrWhiteSpace(input.DisplayNameEn) ? null : input.DisplayNameEn.Trim();
            row.SortOrder = input.SortOrder;
        }

        await _context.SaveChangesAsync(cancellationToken);

        var settings = await TenantRequestTypeSettings.ForOrganizationAsync(_context, organizationId, cancellationToken);
        return GenericResponse<List<TenantRequestTypeSettingDto>>.SuccessResult(settings, "Request type settings saved.");
    }
}
#endregion
