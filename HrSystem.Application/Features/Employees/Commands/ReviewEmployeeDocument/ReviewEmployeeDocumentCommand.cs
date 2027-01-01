using ErrorOr;
using HrSystem.Application.Common.Notifications;
using HrSystem.Application.Common.Security;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Notifications;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Employees.Commands.ReviewEmployeeDocument;

/// <summary>
/// D-20: HR of the employee's branch (or the organization admin) approves or rejects a document the employee
/// uploaded. Only an approved document is part of the record; a rejection needs a note, which the employee sees.
/// Nobody reviews their own document.
/// </summary>
public record ReviewEmployeeDocumentCommand(Guid DocumentId, bool Approve, string? Note)
    : IRequest<ErrorOr<GenericResponse<DocumentReviewResultDto>>>;

public sealed class DocumentReviewResultDto
{
    public Guid Id { get; init; }
    public DocumentReviewStatus ReviewStatus { get; init; }
    public string? ReviewNote { get; init; }
    public DateTime? ReviewedAt { get; init; }
}

public sealed class ReviewEmployeeDocumentCommandHandler(ApplicationDbContext context, INotifier notifier)
    : IRequestHandler<ReviewEmployeeDocumentCommand, ErrorOr<GenericResponse<DocumentReviewResultDto>>>
{
    public const int MaxNoteLength = 500;

    public async Task<ErrorOr<GenericResponse<DocumentReviewResultDto>>> Handle(ReviewEmployeeDocumentCommand request, CancellationToken cancellationToken)
    {
        var note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
        if (!request.Approve && note is null)
            return Error.Validation("Note", "Write why the document is rejected; the employee sees it.");
        if (note?.Length > MaxNoteLength)
            return Error.Validation("Note", $"The note is longer than {MaxNoteLength} characters.");

        var document = await context.EmployeeDocuments
            .Include(d => d.Employee)
            .FirstOrDefaultAsync(d => d.Id == request.DocumentId && !d.IsDeleted, cancellationToken);
        if (document is null || !BranchGuard.InScope(document.Employee.BranchId))
            return Error.NotFound("Documents.NotFound", "Document not found.");
        if (Actor.IsSelf(document.EmployeeId))
            return Error.Forbidden("Documents.OwnDocument", "You cannot review your own document.");
        if (document.ReviewStatus != DocumentReviewStatus.Pending)
            return Error.Conflict("Documents.AlreadyReviewed", "This document was already reviewed.");

        document.ReviewStatus = request.Approve ? DocumentReviewStatus.Approved : DocumentReviewStatus.Rejected;
        document.ReviewNote = note;
        document.ReviewedBy = CurrentUser.Id;
        document.ReviewedAt = DateTime.UtcNow;
        document.MarkAsModified(CurrentUser.Id ?? Guid.Empty);
        await context.SaveChangesAsync(cancellationToken);

        var info = document.DocumentType.GetInfo();
        var employeeUser = await NotificationRecipients.UserOfEmployeeAsync(context, document.EmployeeId, cancellationToken);
        if (employeeUser is { } userId)
        {
            await notifier.NotifyAsync([userId], new NotificationMessage(
                NotificationTypes.DocumentReviewed,
                request.Approve ? $"Your {info.NameEn} was approved" : $"Your {info.NameEn} was rejected",
                request.Approve ? $"تم اعتماد {info.NameAr}" : $"تم رفض {info.NameAr}",
                request.Approve
                    ? $"\"{document.DocumentName}\" is now part of your record."
                    : $"\"{document.DocumentName}\" was rejected. Reason: {note}",
                request.Approve
                    ? $"أصبح المستند \"{document.DocumentName}\" جزءًا من ملفك."
                    : $"تم رفض المستند \"{document.DocumentName}\". السبب: {note}",
                "EmployeeDocument", document.Id, $"document-reviewed:{document.Id}"), cancellationToken);
        }

        return new GenericResponse<DocumentReviewResultDto>
        {
            Success = true,
            Message = request.Approve ? "Document approved." : "Document rejected.",
            Data = new DocumentReviewResultDto
            {
                Id = document.Id, ReviewStatus = document.ReviewStatus, ReviewNote = document.ReviewNote, ReviewedAt = document.ReviewedAt
            }
        };
    }
}
