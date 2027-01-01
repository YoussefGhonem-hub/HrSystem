using ErrorOr;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Employees.Queries.GetPendingEmployeeDocuments;

/// <summary>D-20: HR's review queue: documents employees uploaded that wait for a decision, oldest first.</summary>
public record GetPendingEmployeeDocumentsQuery : IRequest<ErrorOr<GenericResponse<List<PendingDocumentDto>>>>;

public sealed class PendingDocumentDto
{
    public Guid Id { get; init; }
    public Guid EmployeeId { get; init; }
    public string EmployeeCode { get; init; } = string.Empty;
    public string EmployeeNameEn { get; init; } = string.Empty;
    public string EmployeeNameAr { get; init; } = string.Empty;
    public EmployeeDocumentType DocumentType { get; init; }
    public string DocumentTypeNameEn { get; init; } = string.Empty;
    public string DocumentTypeNameAr { get; init; } = string.Empty;
    public string DocumentName { get; init; } = string.Empty;
    public string? Description { get; init; }
    public DateTime? ExpiryDate { get; init; }
    public long FileSize { get; init; }
    public string ContentType { get; init; } = string.Empty;
    public DateTimeOffset UploadedAt { get; init; }
}

public sealed class GetPendingEmployeeDocumentsQueryHandler(ApplicationDbContext context)
    : IRequestHandler<GetPendingEmployeeDocumentsQuery, ErrorOr<GenericResponse<List<PendingDocumentDto>>>>
{
    public async Task<ErrorOr<GenericResponse<List<PendingDocumentDto>>>> Handle(GetPendingEmployeeDocumentsQuery request, CancellationToken cancellationToken)
    {
        var query = context.EmployeeDocuments.AsNoTracking()
            .Where(d => !d.IsDeleted && d.ReviewStatus == DocumentReviewStatus.Pending);

        // MT-07: HR of a branch sees its own branch; the organization admin sees every branch.
        if (!CurrentUser.IsSuperAdmin && !CurrentUser.IsOrganizationAdmin)
        {
            var branchId = CurrentUser.BranchId;
            query = query.Where(d => d.Employee.BranchId == null || d.Employee.BranchId == branchId);
        }

        var rows = await query
            .OrderBy(d => d.CreatedDate)
            .Select(d => new
            {
                d.Id, d.EmployeeId, d.Employee.EmployeeCode,
                NameEn = (d.Employee.FirstNameEn + " " + d.Employee.LastNameEn).Trim(),
                NameAr = (d.Employee.FirstNameAr + " " + d.Employee.LastNameAr).Trim(),
                d.DocumentType, d.DocumentName, d.Description, d.ExpiryDate, d.FileSize, d.ContentType, d.CreatedDate
            })
            .ToListAsync(cancellationToken);

        var items = rows.Select(r =>
        {
            var info = r.DocumentType.GetInfo();
            return new PendingDocumentDto
            {
                Id = r.Id, EmployeeId = r.EmployeeId, EmployeeCode = r.EmployeeCode,
                EmployeeNameEn = r.NameEn, EmployeeNameAr = r.NameAr,
                DocumentType = r.DocumentType, DocumentTypeNameEn = info.NameEn, DocumentTypeNameAr = info.NameAr,
                DocumentName = r.DocumentName, Description = r.Description, ExpiryDate = r.ExpiryDate,
                FileSize = r.FileSize, ContentType = r.ContentType, UploadedAt = r.CreatedDate
            };
        }).ToList();

        return new GenericResponse<List<PendingDocumentDto>> { Success = true, Message = "Pending documents", Data = items };
    }
}
