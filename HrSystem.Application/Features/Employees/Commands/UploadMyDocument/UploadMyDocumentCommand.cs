using ErrorOr;
using HrSystem.Application.Common.Files;
using HrSystem.Application.Common.Notifications;
using HrSystem.Application.Features.Employees.Queries.GetMyDocuments;
using HrSystem.Domain.Entities.Employee;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Notifications;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Storage.AWS3.Services;

namespace HrSystem.Application.Features.Employees.Commands.UploadMyDocument;

/// <summary>
/// D-20 (GAP-23): the employee uploads a document for themselves: national ID, a certificate or a medical report.
/// It waits for HR (Pending) and is part of the record only once approved. The employment contract stays HR's.
/// </summary>
public record UploadMyDocumentCommand(
    EmployeeDocumentType DocumentType,
    string? DocumentName,
    string? Description,
    DateTime? ExpiryDate,
    IFormFile File
) : IRequest<ErrorOr<GenericResponse<DocumentItemDto>>>;

public sealed class UploadMyDocumentCommandHandler(
    ApplicationDbContext context,
    IStorageService storage,
    INotifier notifier) : IRequestHandler<UploadMyDocumentCommand, ErrorOr<GenericResponse<DocumentItemDto>>>
{
    public const int MaxNameLength = 200;
    public const int MaxDescriptionLength = 1000;

    public async Task<ErrorOr<GenericResponse<DocumentItemDto>>> Handle(UploadMyDocumentCommand request, CancellationToken cancellationToken)
    {
        if (CurrentUser.EmployeeId is not { } employeeId || employeeId == Guid.Empty)
            return Error.Forbidden("Documents.NoEmployee", "Only an employee can upload their own documents.");

        if (!Enum.IsDefined(request.DocumentType) || !EmployeeDocumentTypeExtensions.SelfUploadable.Contains(request.DocumentType))
            return Error.Validation("DocumentType",
                "You can upload your national ID, a certificate or a medical report. HR uploads the employment contract.");
        if (request.File is null || request.File.Length == 0)
            return Error.Validation("File", "Choose a file to upload.");
        if (request.DocumentName?.Trim().Length > MaxNameLength)
            return Error.Validation("DocumentName", $"The name is longer than {MaxNameLength} characters.");
        if (request.Description?.Trim().Length > MaxDescriptionLength)
            return Error.Validation("Description", $"The description is longer than {MaxDescriptionLength} characters.");

        var employee = await context.Employees
            .Where(e => e.Id == employeeId)
            .Select(e => new
            {
                e.TenantId, e.BranchId,
                NameEn = (e.FirstNameEn + " " + e.LastNameEn).Trim(),
                NameAr = (e.FirstNameAr + " " + e.LastNameAr).Trim()
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (employee is null)
            return Error.NotFound("Employee.NotFound", "Employee not found.");

        var stored = await storage.Upload(request.File, cancellationToken);
        if (string.IsNullOrWhiteSpace(stored.Key))
            return Error.Failure("Documents.UploadFailed", "File upload failed.");

        var info = request.DocumentType.GetInfo();
        var document = new EmployeeDocument
        {
            EmployeeId = employeeId,
            DocumentType = request.DocumentType,
            DocumentName = string.IsNullOrWhiteSpace(request.DocumentName) ? info.NameEn : request.DocumentName.Trim(),
            FilePath = stored.Key,
            Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            ExpiryDate = request.ExpiryDate?.Date,
            FileSize = request.File.Length,
            ContentType = FileUploadRules.ContentTypeFor(request.File.FileName), // SEC-29: from the server
            ReviewStatus = DocumentReviewStatus.Pending,
            TenantId = employee.TenantId,
            BranchId = employee.BranchId
        };
        document.MarkAsCreated(CurrentUser.Id ?? Guid.Empty);
        context.EmployeeDocuments.Add(document);
        await context.SaveChangesAsync(cancellationToken);

        var hr = await NotificationRecipients.HrOfBranchAsync(context, employee.TenantId, employee.BranchId, cancellationToken);
        await notifier.NotifyAsync(hr.Where(id => id != CurrentUser.Id), new NotificationMessage(
            NotificationTypes.DocumentSubmitted,
            $"New document to review: {info.NameEn}",
            $"مستند جديد للمراجعة: {info.NameAr}",
            $"{employee.NameEn} uploaded \"{document.DocumentName}\". It counts once HR approves it.",
            $"رفع {employee.NameAr} المستند \"{document.DocumentName}\"، ولا يُعتمد إلا بعد موافقة الموارد البشرية.",
            "EmployeeDocument", document.Id, $"document-submitted:{document.Id}"), cancellationToken);

        return new GenericResponse<DocumentItemDto>
        {
            Success = true,
            Message = "Document uploaded; it waits for HR approval.",
            Data = new DocumentItemDto
            {
                Id = document.Id,
                DocumentType = document.DocumentType,
                DocumentTypeNameEn = info.NameEn,
                DocumentTypeNameAr = info.NameAr,
                DocumentName = document.DocumentName,
                FileUrl = await storage.DownloadFileUrl(stored.Key, cancellationToken),
                FilePath = document.FilePath,
                ContentType = document.ContentType,
                FileSize = document.FileSize,
                ExpiryDate = document.ExpiryDate,
                Description = document.Description,
                Category = info.Category,
                ReviewStatus = document.ReviewStatus
            }
        };
    }
}
