using ErrorOr;
using HrSystem.Application.Common.PaginatedList;
using HrSystem.Application.Common.Security;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Employees.Queries.GetEmployeeDirectory;

/// <summary>
/// D-21 (GAP-21): the company directory. Everyone in the organization sees the name, job title and department of
/// every current employee, across branches. The phone number is shown only to the employee's direct manager, to HR
/// within their scope (their branch; OrganizationAdmin the whole company) and to the employee themself; for anyone
/// else it is null. Nothing else (email, national ID, salary, address) is exposed here.
/// </summary>
public record GetEmployeeDirectoryQuery(string? Search, Guid? DepartmentId, int PageNumber = 1, int PageSize = 20)
    : IRequest<ErrorOr<GenericResponse<PagedResult<DirectoryEntryDto>>>>;

public sealed class DirectoryEntryDto
{
    public Guid EmployeeId { get; init; }
    public string FullNameEn { get; init; } = string.Empty;
    public string FullNameAr { get; init; } = string.Empty;
    public string? JobTitleEn { get; init; }
    public string? JobTitleAr { get; init; }
    public Guid? DepartmentId { get; init; }
    public string? DepartmentNameEn { get; init; }
    public string? DepartmentNameAr { get; init; }

    /// <summary>Null unless the caller is the direct manager, HR in scope, or the employee.</summary>
    public string? PhoneNumber { get; init; }
    public string? MobileNumber { get; init; }
}

public sealed class GetEmployeeDirectoryQueryHandler(ApplicationDbContext context)
    : IRequestHandler<GetEmployeeDirectoryQuery, ErrorOr<GenericResponse<PagedResult<DirectoryEntryDto>>>>
{
    public const int MaxSearchLength = 100;

    public async Task<ErrorOr<GenericResponse<PagedResult<DirectoryEntryDto>>>> Handle(
        GetEmployeeDirectoryQuery request, CancellationToken cancellationToken)
    {
        if (CurrentUser.OrganizationId is not { } organizationId || organizationId == Guid.Empty)
            return Error.Forbidden("Directory.NoOrganization", "The directory belongs to an organization.");

        var search = request.Search?.Trim();
        if (search is { Length: > MaxSearchLength })
            return Error.Validation("Directory.Search", $"Search is at most {MaxSearchLength} characters.");

        var me = CurrentUser.EmployeeId ?? Guid.Empty;
        var hr = Actor.IsHrStaff;
        var organizationWide = BranchGuard.IsOrganizationWide;
        var myBranch = CurrentUser.BranchId;

        // The tenant filter already limits rows to the caller's organization; the explicit check keeps the
        // self-access clause of that filter from ever adding an employee of another organization.
        var query = context.Employees.AsNoTracking()
            .Where(e => e.TenantId == organizationId
                        && e.StatusId != EmployeeStatusIds.Terminated
                        && e.StatusId != EmployeeStatusIds.Resigned);

        if (request.DepartmentId is { } departmentId)
            query = query.Where(e => e.DepartmentId == departmentId);

        if (!string.IsNullOrEmpty(search))
        {
            query = query.Where(e =>
                (e.FirstNameEn + " " + e.LastNameEn).Contains(search)
                || (e.FirstNameAr + " " + e.LastNameAr).Contains(search)
                || (e.JobTitle != null && (e.JobTitle.TitleEn.Contains(search) || e.JobTitle.TitleAr.Contains(search)))
                || (e.Department != null && (e.Department.NameEn.Contains(search) || e.Department.NameAr.Contains(search))));
        }

        var page = await query
            .OrderBy(e => e.FirstNameEn).ThenBy(e => e.LastNameEn).ThenBy(e => e.Id)
            .Select(e => new
            {
                Entry = new DirectoryEntryDto
                {
                    EmployeeId = e.Id,
                    FullNameEn = e.FirstNameEn + " " + e.LastNameEn,
                    FullNameAr = e.FirstNameAr + " " + e.LastNameAr,
                    JobTitleEn = e.JobTitle != null ? e.JobTitle.TitleEn : null,
                    JobTitleAr = e.JobTitle != null ? e.JobTitle.TitleAr : null,
                    DepartmentId = e.DepartmentId,
                    DepartmentNameEn = e.Department != null ? e.Department.NameEn : null,
                    DepartmentNameAr = e.Department != null ? e.Department.NameAr : null
                },
                ShowPhone = (me != Guid.Empty && (e.Id == me || e.DirectManagerId == me))
                            || (hr && (organizationWide || e.BranchId == null || e.BranchId == myBranch)),
                e.PhoneNumber,
                e.MobileNumber
            })
            .ToPagedResultAsync(request.PageNumber, request.PageSize, cancellationToken);

        var items = page.Items.Select(row => row.ShowPhone
                ? new DirectoryEntryDto
                {
                    EmployeeId = row.Entry.EmployeeId,
                    FullNameEn = row.Entry.FullNameEn,
                    FullNameAr = row.Entry.FullNameAr,
                    JobTitleEn = row.Entry.JobTitleEn,
                    JobTitleAr = row.Entry.JobTitleAr,
                    DepartmentId = row.Entry.DepartmentId,
                    DepartmentNameEn = row.Entry.DepartmentNameEn,
                    DepartmentNameAr = row.Entry.DepartmentNameAr,
                    PhoneNumber = string.IsNullOrWhiteSpace(row.PhoneNumber) ? null : row.PhoneNumber,
                    MobileNumber = string.IsNullOrWhiteSpace(row.MobileNumber) ? null : row.MobileNumber
                }
                : row.Entry)
            .ToList();

        return new GenericResponse<PagedResult<DirectoryEntryDto>>
        {
            Success = true,
            Message = "Directory retrieved successfully",
            Data = PagedResult<DirectoryEntryDto>.Create(items, page.TotalCount, page.PageNumber, page.PageSize)
        };
    }
}
