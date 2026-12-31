using ErrorOr;
using HrSystem.Application.Features.EmployeeRequests.Dtos;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using HrSystem.Application.Features.EmployeeRequests.Common;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.EmployeeRequests.Commands.OvertimeTypes;

#region Create OvertimeType
public record CreateOvertimeTypeCommand(
    string NameAr,
    string NameEn,
    string? Description,
    decimal DefaultMultiplier,
    bool RequiresManagerApproval,
    bool RequireAttachment,
    bool IsActive,
    int SortOrder,
    decimal? MaxHoursPerDay = null
) : IRequest<ErrorOr<GenericResponse<OvertimeTypeDetailDto>>>;

public class CreateOvertimeTypeCommandHandler : IRequestHandler<CreateOvertimeTypeCommand, ErrorOr<GenericResponse<OvertimeTypeDetailDto>>>
{
    private readonly ApplicationDbContext _context;

    public CreateOvertimeTypeCommandHandler(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ErrorOr<GenericResponse<OvertimeTypeDetailDto>>> Handle(
        CreateOvertimeTypeCommand request,
        CancellationToken cancellationToken)
    {
        var entity = new OvertimeType
        {
            NameAr = request.NameAr,
            NameEn = request.NameEn,
            Description = request.Description,
            DefaultMultiplier = request.DefaultMultiplier,
            MaxHoursPerDay = request.MaxHoursPerDay,
            RequiresManagerApproval = request.RequiresManagerApproval,
            RequireAttachment = request.RequireAttachment,
            IsActive = request.IsActive,
            SortOrder = request.SortOrder,
            CreatedDate = DateTimeOffset.UtcNow
        };

        var nameConflict = await RequestSubTypeScope.NameConflictAsync(_context.OvertimeTypes, null, request.NameEn, request.NameAr, cancellationToken);
        if (nameConflict.HasValue)
            return nameConflict.Value;

        entity.TenantId = RequestSubTypeScope.TenantId;
        _context.OvertimeTypes.Add(entity);
        await _context.SaveChangesAsync(cancellationToken);

        var dto = new OvertimeTypeDetailDto
        {
            Id = entity.Id,
            NameAr = entity.NameAr,
            NameEn = entity.NameEn,
            Description = entity.Description,
            DefaultMultiplier = entity.DefaultMultiplier,
            MaxHoursPerDay = entity.MaxHoursPerDay,
            RequiresManagerApproval = entity.RequiresManagerApproval,
            RequireAttachment = entity.RequireAttachment,
            IsActive = entity.IsActive,
            SortOrder = entity.SortOrder,
            CreatedDate = entity.CreatedDate,
            ModifiedDate = entity.ModifiedDate
        };

        return GenericResponse<OvertimeTypeDetailDto>.SuccessResult(dto, "Overtime type created successfully");
    }
}
#endregion

#region Update OvertimeType
public record UpdateOvertimeTypeCommand(
    Guid Id,
    string NameAr,
    string NameEn,
    string? Description,
    decimal DefaultMultiplier,
    bool RequiresManagerApproval,
    bool RequireAttachment,
    bool IsActive,
    int SortOrder,
    decimal? MaxHoursPerDay = null
) : IRequest<ErrorOr<GenericResponse<OvertimeTypeDetailDto>>>;

public class UpdateOvertimeTypeCommandHandler : IRequestHandler<UpdateOvertimeTypeCommand, ErrorOr<GenericResponse<OvertimeTypeDetailDto>>>
{
    private readonly ApplicationDbContext _context;

    public UpdateOvertimeTypeCommandHandler(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ErrorOr<GenericResponse<OvertimeTypeDetailDto>>> Handle(
        UpdateOvertimeTypeCommand request,
        CancellationToken cancellationToken)
    {
        var entity = await RequestSubTypeScope.Scoped(_context.OvertimeTypes).FirstOrDefaultAsync(x => x.Id == request.Id, cancellationToken);
        if (entity == null)
            return Error.NotFound(description: "Overtime type not found.");

        var nameConflict = await RequestSubTypeScope.NameConflictAsync(_context.OvertimeTypes, entity.Id, request.NameEn, request.NameAr, cancellationToken);
        if (nameConflict.HasValue)
            return nameConflict.Value;

        entity.NameAr = request.NameAr;
        entity.NameEn = request.NameEn;
        entity.Description = request.Description;
        entity.DefaultMultiplier = request.DefaultMultiplier;
        entity.MaxHoursPerDay = request.MaxHoursPerDay;
        entity.RequiresManagerApproval = request.RequiresManagerApproval;
        entity.RequireAttachment = request.RequireAttachment;
        entity.IsActive = request.IsActive;
        entity.SortOrder = request.SortOrder;
        entity.ModifiedDate = DateTimeOffset.UtcNow;

        await _context.SaveChangesAsync(cancellationToken);

        var dto = new OvertimeTypeDetailDto
        {
            Id = entity.Id,
            NameAr = entity.NameAr,
            NameEn = entity.NameEn,
            Description = entity.Description,
            DefaultMultiplier = entity.DefaultMultiplier,
            MaxHoursPerDay = entity.MaxHoursPerDay,
            RequiresManagerApproval = entity.RequiresManagerApproval,
            RequireAttachment = entity.RequireAttachment,
            IsActive = entity.IsActive,
            SortOrder = entity.SortOrder,
            CreatedDate = entity.CreatedDate,
            ModifiedDate = entity.ModifiedDate
        };

        return GenericResponse<OvertimeTypeDetailDto>.SuccessResult(dto, "Overtime type updated successfully");
    }
}
#endregion

#region Delete OvertimeType
public record DeleteOvertimeTypeCommand(Guid Id) : IRequest<ErrorOr<GenericResponse>>;

public class DeleteOvertimeTypeCommandHandler : IRequestHandler<DeleteOvertimeTypeCommand, ErrorOr<GenericResponse>>
{
    private readonly ApplicationDbContext _context;

    public DeleteOvertimeTypeCommandHandler(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ErrorOr<GenericResponse>> Handle(
        DeleteOvertimeTypeCommand request,
        CancellationToken cancellationToken)
    {
        var entity = await RequestSubTypeScope.Scoped(_context.OvertimeTypes).FirstOrDefaultAsync(x => x.Id == request.Id, cancellationToken);
        if (entity == null)
            return Error.NotFound(description: "Overtime type not found.");

        var deleted = await RequestSubTypeScope.DeleteAsync(_context, entity, cancellationToken);
        if (deleted.IsError)
            return deleted.Errors;

        return GenericResponse.SuccessResult("Overtime type deleted successfully");
    }
}
#endregion
