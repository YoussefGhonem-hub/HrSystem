using HrSystem.Application.Common.Security;
using ErrorOr;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Storage.AWS3.Services;

namespace HrSystem.Application.Features.Employees.Queries.GetEmployeeDocuments;

/// <summary>
/// Query to get documents for a specific employee (HR or owner)
/// </summary>
public record GetEmployeeDocumentsQuery(Guid EmployeeId)
    : IRequest<ErrorOr<GenericResponse<List<Employees.Queries.GetMyDocuments.DocumentGroupDto>>>>;

public class GetEmployeeDocumentsQueryHandler : IRequestHandler<GetEmployeeDocumentsQuery, ErrorOr<GenericResponse<List<Employees.Queries.GetMyDocuments.DocumentGroupDto>>>>
{
    private readonly ApplicationDbContext _context;
    private readonly IStorageService _storage;

    public GetEmployeeDocumentsQueryHandler(ApplicationDbContext context, IStorageService storage)
    {
        _context = context;
        _storage = storage;
    }

    public async Task<ErrorOr<GenericResponse<List<Employees.Queries.GetMyDocuments.DocumentGroupDto>>>> Handle(
        GetEmployeeDocumentsQuery request,
        CancellationToken cancellationToken)
    {
        var isHr = Actor.IsHrStaff; // EMP-14

        if (!isHr)
        {
            var currentEmployeeId = CurrentUser.EmployeeId;
            if (!currentEmployeeId.HasValue || currentEmployeeId.Value != request.EmployeeId)
            {
                return Error.Forbidden("Documents.Unauthorized", "Not allowed to access employee documents");
            }
        }

        var rawDocuments = await _context.EmployeeDocuments
            .AsNoTracking()
            .Where(d => !d.IsDeleted && d.EmployeeId == request.EmployeeId)
            .OrderBy(d => d.DocumentType)
            .ThenBy(d => d.DocumentName)
            .Select(d => new
            {
                d.Id,
                d.DocumentType,
                d.DocumentName,
                d.FileUrl,
                d.FilePath,
                d.ContentType,
                d.FileSize,
                d.ExpiryDate,
                d.Description,
                d.ReviewStatus,
                d.ReviewNote,
                d.ReviewedAt
            })
            .ToListAsync(cancellationToken);

        var documents = rawDocuments.Select(d =>
        {
            var info = d.DocumentType.GetInfo();
            return new Employees.Queries.GetMyDocuments.DocumentItemDto
            {
                Id = d.Id,
                DocumentType = d.DocumentType,
                DocumentTypeNameEn = info.NameEn,
                DocumentTypeNameAr = info.NameAr,
                DocumentName = d.DocumentName,
                FileUrl = d.FileUrl ?? d.FilePath,
                FilePath = d.FilePath,
                ContentType = d.ContentType,
                FileSize = d.FileSize,
                ExpiryDate = d.ExpiryDate,
                Description = d.Description,
                Category = info.Category,
                ReviewStatus = d.ReviewStatus,
                ReviewNote = d.ReviewNote,
                ReviewedAt = d.ReviewedAt
            };
        }).ToList();

        foreach (var document in documents)
        {
            if (!string.IsNullOrWhiteSpace(document.FilePath))
            {
                document.FileUrl = await _storage.DownloadFileUrl(document.FilePath, cancellationToken);
            }
        }

        var groups = documents
            .GroupBy(d => d.Category)
            .Select(g => new Employees.Queries.GetMyDocuments.DocumentGroupDto
            {
                CategoryKey = g.Key,
                CategoryNameEn = Employees.Queries.GetMyDocuments.DocumentCategoryHelper.GetCategoryNameEn(g.Key),
                CategoryNameAr = Employees.Queries.GetMyDocuments.DocumentCategoryHelper.GetCategoryNameAr(g.Key),
                Items = g.ToList()
            })
            .OrderBy(g => g.CategoryKey)
            .ToList();

        return new GenericResponse<List<Employees.Queries.GetMyDocuments.DocumentGroupDto>>
        {
            Success = true,
            Message = "Documents retrieved successfully",
            Data = groups
        };
    }
}
