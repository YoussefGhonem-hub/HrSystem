using HrSystem.Domain.Entities.Employee;
using HrSystem.Shared.CurrentUser;

namespace HrSystem.Application.Features.Employees.Common;

/// <summary>
/// SEC-23: documents are never deleted from storage. When a file is replaced, the previous file's key is kept
/// on a soft-deleted copy of the row, so HR (or support) can recover it.
/// </summary>
public static class DocumentHistory
{
    public static EmployeeDocument PreviousVersion(EmployeeDocument current, string previousFilePath)
    {
        var previous = new EmployeeDocument
        {
            Id = Guid.NewGuid(),
            TenantId = current.TenantId,
            BranchId = current.BranchId,
            EmployeeId = current.EmployeeId,
            DocumentType = current.DocumentType,
            DocumentName = current.DocumentName,
            Description = current.Description,
            ExpiryDate = current.ExpiryDate,
            FilePath = previousFilePath,
            ContentType = current.ContentType
        };
        previous.MarkAsDeleted(CurrentUser.Id ?? Guid.Empty);
        return previous;
    }
}
