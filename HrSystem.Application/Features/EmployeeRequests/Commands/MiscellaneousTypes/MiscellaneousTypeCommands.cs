using ErrorOr;
using HrSystem.Application.Features.EmployeeRequests.Dtos;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using HrSystem.Application.Features.EmployeeRequests.Common;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.EmployeeRequests.Commands.MiscellaneousTypes;

#region Create MiscellaneousType
public record CreateMiscellaneousTypeCommand(
    string NameAr,
    string NameEn,
    string? Description,
    bool RequiresManagerApproval,
    bool RequireAttachment,
    bool IsActive,
    int SortOrder
) : IRequest<ErrorOr<GenericResponse<MiscellaneousTypeDetailDto>>>;

public class CreateMiscellaneousTypeCommandHandler : IRequestHandler<CreateMiscellaneousTypeCommand, ErrorOr<GenericResponse<MiscellaneousTypeDetailDto>>>
{
    private readonly ApplicationDbContext _context;

    public CreateMiscellaneousTypeCommandHandler(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ErrorOr<GenericResponse<MiscellaneousTypeDetailDto>>> Handle(
        CreateMiscellaneousTypeCommand request,
        CancellationToken cancellationToken)
    {
        var entity = new MiscellaneousType
        {
            NameAr = request.NameAr,
            NameEn = request.NameEn,
            Description = request.Description,
            RequiresManagerApproval = request.RequiresManagerApproval,
            RequireAttachment = request.RequireAttachment,
            IsActive = request.IsActive,
            SortOrder = request.SortOrder,
            CreatedDate = DateTimeOffset.UtcNow
        };

        var nameConflict = await RequestSubTypeScope.NameConflictAsync(_context.MiscellaneousTypes, null, request.NameEn, request.NameAr, cancellationToken);
        if (nameConflict.HasValue)
            return nameConflict.Value;

        entity.TenantId = RequestSubTypeScope.TenantId;
        _context.MiscellaneousTypes.Add(entity);
        await _context.SaveChangesAsync(cancellationToken);

        var dto = new MiscellaneousTypeDetailDto
        {
            Id = entity.Id,
            NameAr = entity.NameAr,
            NameEn = entity.NameEn,
            Description = entity.Description,
            RequiresManagerApproval = entity.RequiresManagerApproval,
            RequireAttachment = entity.RequireAttachment,
            IsActive = entity.IsActive,
            SortOrder = entity.SortOrder,
            CreatedDate = entity.CreatedDate,
            ModifiedDate = entity.ModifiedDate
        };

        return GenericResponse<MiscellaneousTypeDetailDto>.SuccessResult(dto, "Miscellaneous type created successfully");
    }
}
#endregion

#region Update MiscellaneousType
public record UpdateMiscellaneousTypeCommand(
    Guid Id,
    string NameAr,
    string NameEn,
    string? Description,
    bool RequiresManagerApproval,
    bool RequireAttachment,
    bool IsActive,
    int SortOrder
) : IRequest<ErrorOr<GenericResponse<MiscellaneousTypeDetailDto>>>;

public class UpdateMiscellaneousTypeCommandHandler : IRequestHandler<UpdateMiscellaneousTypeCommand, ErrorOr<GenericResponse<MiscellaneousTypeDetailDto>>>
{
    private readonly ApplicationDbContext _context;

    public UpdateMiscellaneousTypeCommandHandler(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ErrorOr<GenericResponse<MiscellaneousTypeDetailDto>>> Handle(
        UpdateMiscellaneousTypeCommand request,
        CancellationToken cancellationToken)
    {
        var entity = await RequestSubTypeScope.Scoped(_context.MiscellaneousTypes).FirstOrDefaultAsync(x => x.Id == request.Id, cancellationToken);
        if (entity == null)
            return Error.NotFound(description: "Miscellaneous type not found.");

        var nameConflict = await RequestSubTypeScope.NameConflictAsync(_context.MiscellaneousTypes, entity.Id, request.NameEn, request.NameAr, cancellationToken);
        if (nameConflict.HasValue)
            return nameConflict.Value;

        entity.NameAr = request.NameAr;
        entity.NameEn = request.NameEn;
        entity.Description = request.Description;
        entity.RequiresManagerApproval = request.RequiresManagerApproval;
        entity.RequireAttachment = request.RequireAttachment;
        entity.IsActive = request.IsActive;
        entity.SortOrder = request.SortOrder;
        entity.ModifiedDate = DateTimeOffset.UtcNow;

        await _context.SaveChangesAsync(cancellationToken);

        var dto = new MiscellaneousTypeDetailDto
        {
            Id = entity.Id,
            NameAr = entity.NameAr,
            NameEn = entity.NameEn,
            Description = entity.Description,
            RequiresManagerApproval = entity.RequiresManagerApproval,
            RequireAttachment = entity.RequireAttachment,
            IsActive = entity.IsActive,
            SortOrder = entity.SortOrder,
            CreatedDate = entity.CreatedDate,
            ModifiedDate = entity.ModifiedDate
        };

        return GenericResponse<MiscellaneousTypeDetailDto>.SuccessResult(dto, "Miscellaneous type updated successfully");
    }
}
#endregion

#region Delete MiscellaneousType
public record DeleteMiscellaneousTypeCommand(Guid Id) : IRequest<ErrorOr<GenericResponse>>;

public class DeleteMiscellaneousTypeCommandHandler : IRequestHandler<DeleteMiscellaneousTypeCommand, ErrorOr<GenericResponse>>
{
    private readonly ApplicationDbContext _context;

    public DeleteMiscellaneousTypeCommandHandler(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ErrorOr<GenericResponse>> Handle(
        DeleteMiscellaneousTypeCommand request,
        CancellationToken cancellationToken)
    {
        var entity = await RequestSubTypeScope.Scoped(_context.MiscellaneousTypes).FirstOrDefaultAsync(x => x.Id == request.Id, cancellationToken);
        if (entity == null)
            return Error.NotFound(description: "Miscellaneous type not found.");

        var deleted = await RequestSubTypeScope.DeleteAsync(_context, entity, cancellationToken);
        if (deleted.IsError)
            return deleted.Errors;

        return GenericResponse.SuccessResult("Miscellaneous type deleted successfully");
    }
}
#endregion
