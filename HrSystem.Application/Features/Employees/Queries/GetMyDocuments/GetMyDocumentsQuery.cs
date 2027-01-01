using ErrorOr;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Storage.AWS3.Services;

namespace HrSystem.Application.Features.Employees.Queries.GetMyDocuments;

/// <summary>
/// Query to get grouped documents for the currently logged-in user
/// </summary>
public record GetMyDocumentsQuery : IRequest<ErrorOr<GenericResponse<List<DocumentGroupDto>>>>;

public class GetMyDocumentsQueryHandler : IRequestHandler<GetMyDocumentsQuery, ErrorOr<GenericResponse<List<DocumentGroupDto>>>>
{
    private readonly ApplicationDbContext _context;
    private readonly IStorageService _storage;

    public GetMyDocumentsQueryHandler(ApplicationDbContext context, IStorageService storage)
    {
        _context = context;
        _storage = storage;
    }

    public async Task<ErrorOr<GenericResponse<List<DocumentGroupDto>>>> Handle(
        GetMyDocumentsQuery request,
        CancellationToken cancellationToken)
    {
        Guid? employeeId = CurrentUser.EmployeeId;

        if (!employeeId.HasValue || employeeId.Value == Guid.Empty)
        {
            var userId = CurrentUser.Id;
            if (userId.HasValue)
            {
                employeeId = await _context.Employees
                    .Where(e => e.UserId == userId)
                    .Select(e => e.Id)
                    .FirstOrDefaultAsync(cancellationToken);
            }
        }

        if (!employeeId.HasValue || employeeId.Value == Guid.Empty)
        {
            return Error.Forbidden("Documents.Unauthorized", "Current user is not linked to an employee");
        }

        var rawDocuments = await _context.EmployeeDocuments
            .AsNoTracking()
            .Where(d => !d.IsDeleted && d.EmployeeId == employeeId.Value)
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
            return new DocumentItemDto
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
            .Select(g => new DocumentGroupDto
            {
                CategoryKey = g.Key,
                CategoryNameEn = DocumentCategoryHelper.GetCategoryNameEn(g.Key),
                CategoryNameAr = DocumentCategoryHelper.GetCategoryNameAr(g.Key),
                Items = g.ToList()
            })
            .OrderBy(g => g.CategoryKey)
            .ToList();

        return new GenericResponse<List<DocumentGroupDto>>
        {
            Success = true,
            Message = "Documents retrieved successfully",
            Data = groups
        };
    }

}
