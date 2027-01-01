using ErrorOr;
using HrSystem.Application.Features.EmployeeRequests.Dtos;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using HrSystem.Application.Features.EmployeeRequests.Common;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.EmployeeRequests.Commands.VacationTypes;

#region Create VacationType
public record CreateVacationTypeCommand(
    string NameAr,
    string NameEn,
    string? Description,
    bool IsPaid,
    bool RequiresManagerApproval,
    bool RequireAttachment,
    bool IsActive,
    int SortOrder,
    int? MaxDaysPerYear,
    int? MaxCarryOverDays = null
) : IRequest<ErrorOr<GenericResponse<VacationTypeDetailDto>>>;

public class CreateVacationTypeCommandHandler : IRequestHandler<CreateVacationTypeCommand, ErrorOr<GenericResponse<VacationTypeDetailDto>>>
{
    private readonly ApplicationDbContext _context;

    public CreateVacationTypeCommandHandler(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ErrorOr<GenericResponse<VacationTypeDetailDto>>> Handle(
        CreateVacationTypeCommand request,
        CancellationToken cancellationToken)
    {
        var entity = new VacationType
        {
            NameAr = request.NameAr,
            NameEn = request.NameEn,
            Description = request.Description,
            IsPaid = request.IsPaid,
            RequiresManagerApproval = request.RequiresManagerApproval,
            RequireAttachment = request.RequireAttachment,
            IsActive = request.IsActive,
            SortOrder = request.SortOrder,
            MaxDaysPerYear = request.MaxDaysPerYear,
            MaxCarryOverDays = request.MaxCarryOverDays,
            CreatedDate = DateTimeOffset.UtcNow
        };

        var nameConflict = await RequestSubTypeScope.NameConflictAsync(_context.VacationTypes, null, request.NameEn, request.NameAr, cancellationToken);
        if (nameConflict.HasValue)
            return nameConflict.Value;

        entity.TenantId = RequestSubTypeScope.TenantId;
        _context.VacationTypes.Add(entity);
        await _context.SaveChangesAsync(cancellationToken);

        var dto = new VacationTypeDetailDto
        {
            Id = entity.Id,
            NameAr = entity.NameAr,
            NameEn = entity.NameEn,
            Description = entity.Description,
            IsPaid = entity.IsPaid,
            RequiresManagerApproval = entity.RequiresManagerApproval,
            RequireAttachment = entity.RequireAttachment,
            IsActive = entity.IsActive,
            SortOrder = entity.SortOrder,
            MaxDaysPerYear = entity.MaxDaysPerYear,
            MaxCarryOverDays = entity.MaxCarryOverDays,
            CreatedDate = entity.CreatedDate,
            ModifiedDate = entity.ModifiedDate
        };

        return GenericResponse<VacationTypeDetailDto>.SuccessResult(dto, "Vacation type created successfully");
    }
}
#endregion

#region Update VacationType
public record UpdateVacationTypeCommand(
    Guid Id,
    string NameAr,
    string NameEn,
    string? Description,
    bool IsPaid,
    bool RequiresManagerApproval,
    bool RequireAttachment,
    bool IsActive,
    int SortOrder,
    int? MaxDaysPerYear,
    int? MaxCarryOverDays = null
) : IRequest<ErrorOr<GenericResponse<VacationTypeDetailDto>>>;

public class UpdateVacationTypeCommandHandler : IRequestHandler<UpdateVacationTypeCommand, ErrorOr<GenericResponse<VacationTypeDetailDto>>>
{
    private readonly ApplicationDbContext _context;

    public UpdateVacationTypeCommandHandler(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ErrorOr<GenericResponse<VacationTypeDetailDto>>> Handle(
        UpdateVacationTypeCommand request,
        CancellationToken cancellationToken)
    {
        var entity = await RequestSubTypeScope.Scoped(_context.VacationTypes).FirstOrDefaultAsync(x => x.Id == request.Id, cancellationToken);
        if (entity == null)
            return Error.NotFound(description: "Vacation type not found.");

        var nameConflict = await RequestSubTypeScope.NameConflictAsync(_context.VacationTypes, entity.Id, request.NameEn, request.NameAr, cancellationToken);
        if (nameConflict.HasValue)
            return nameConflict.Value;

        entity.NameAr = request.NameAr;
        entity.NameEn = request.NameEn;
        entity.Description = request.Description;
        entity.IsPaid = request.IsPaid;
        entity.RequiresManagerApproval = request.RequiresManagerApproval;
        entity.RequireAttachment = request.RequireAttachment;
        entity.IsActive = request.IsActive;
        entity.SortOrder = request.SortOrder;
        entity.MaxDaysPerYear = request.MaxDaysPerYear;
        entity.MaxCarryOverDays = request.MaxCarryOverDays;
        entity.ModifiedDate = DateTimeOffset.UtcNow;

        await _context.SaveChangesAsync(cancellationToken);

        var dto = new VacationTypeDetailDto
        {
            Id = entity.Id,
            NameAr = entity.NameAr,
            NameEn = entity.NameEn,
            Description = entity.Description,
            IsPaid = entity.IsPaid,
            RequiresManagerApproval = entity.RequiresManagerApproval,
            RequireAttachment = entity.RequireAttachment,
            IsActive = entity.IsActive,
            SortOrder = entity.SortOrder,
            MaxDaysPerYear = entity.MaxDaysPerYear,
            MaxCarryOverDays = entity.MaxCarryOverDays,
            CreatedDate = entity.CreatedDate,
            ModifiedDate = entity.ModifiedDate
        };

        return GenericResponse<VacationTypeDetailDto>.SuccessResult(dto, "Vacation type updated successfully");
    }
}
#endregion

#region Delete VacationType
public record DeleteVacationTypeCommand(Guid Id) : IRequest<ErrorOr<GenericResponse>>;

public class DeleteVacationTypeCommandHandler : IRequestHandler<DeleteVacationTypeCommand, ErrorOr<GenericResponse>>
{
    private readonly ApplicationDbContext _context;

    public DeleteVacationTypeCommandHandler(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ErrorOr<GenericResponse>> Handle(
        DeleteVacationTypeCommand request,
        CancellationToken cancellationToken)
    {
        var entity = await RequestSubTypeScope.Scoped(_context.VacationTypes).FirstOrDefaultAsync(x => x.Id == request.Id, cancellationToken);
        if (entity == null)
            return Error.NotFound(description: "Vacation type not found.");

        var deleted = await RequestSubTypeScope.DeleteAsync(_context, entity, cancellationToken);
        if (deleted.IsError)
            return deleted.Errors;

        return GenericResponse.SuccessResult("Vacation type deleted successfully");
    }
}
#endregion
