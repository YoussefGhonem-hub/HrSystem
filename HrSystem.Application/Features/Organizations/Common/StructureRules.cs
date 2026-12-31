using ErrorOr;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Organizations.Common;

/// <summary>P9 (DATA-11, STR-03, STR-04): errors for structure changes that would orphan data.</summary>
public static class StructureErrors
{
    public static Error DepartmentHasEmployees(string name) => Error.Conflict("Department.HasEmployees",
        $"Department '{name}' still has employees. Move them to another department first.");
    public static Error DepartmentHasChildren(string name) => Error.Conflict("Department.HasChildren",
        $"Department '{name}' has sub-departments. Delete or move them first.");
    public static Error DepartmentHasKpis(string name) => Error.Conflict("Department.HasKpis",
        $"Department '{name}' has KPIs. Delete or move them first.");
    public static Error JobTitleHasEmployees(string name) => Error.Conflict("JobTitle.HasEmployees",
        $"Job title '{name}' is still assigned to employees.");
    public static Error JobTitleHasKpis(string name) => Error.Conflict("JobTitle.HasKpis",
        $"Job title '{name}' has KPIs. Delete or move them first.");
    public static Error BranchHasEmployees(string name) => Error.Conflict("Branch.HasActiveEmployees",
        $"Branch '{name}' still has active employees. Move them to another branch first.");
    public static readonly Error DepartmentCycle = Error.Validation("Department.Cycle",
        "A department cannot be placed under itself or under one of its own sub-departments.");
    public static readonly Error ParentNotFound = Error.Validation("Department.ParentNotFound",
        "The parent department does not exist in this organization.");
}

/// <summary>
/// Rules shared by both ways of editing the structure: the wizard save (<c>Organizations/{id}/structure</c>,
/// <c>/branches</c>) and the CRUD endpoints (Departments, JobTitles, Branches). One place, so they agree.
/// </summary>
public interface IStructureRules
{
    /// <summary>
    /// A department can go only when nobody works in it (left employees excepted), it has no KPIs and no
    /// sub-department that stays. <paramref name="deletedTogether"/>: departments removed in the same save.
    /// </summary>
    Task<Error?> CanDeleteDepartmentAsync(Guid departmentId, string name, IReadOnlySet<Guid> deletedTogether, CancellationToken ct);

    Task<Error?> CanDeleteJobTitleAsync(Guid jobTitleId, string name, CancellationToken ct);

    Task<Error?> CanDeleteBranchAsync(Guid branchId, string name, CancellationToken ct);
}

public sealed class StructureRules : IStructureRules
{
    private readonly ApplicationDbContext _context;

    public StructureRules(ApplicationDbContext context) => _context = context;

    public async Task<Error?> CanDeleteDepartmentAsync(Guid departmentId, string name, IReadOnlySet<Guid> deletedTogether, CancellationToken ct)
    {
        if (await _context.Employees.IgnoreQueryFilters().AnyAsync(e => e.DepartmentId == departmentId && !e.IsDeleted
                && e.StatusId != EmployeeStatusIds.Terminated && e.StatusId != EmployeeStatusIds.Resigned, ct))
            return StructureErrors.DepartmentHasEmployees(name);

        var children = await _context.Departments.IgnoreQueryFilters()
            .Where(d => d.ParentDepartmentId == departmentId && !d.IsDeleted)
            .Select(d => d.Id)
            .ToListAsync(ct);
        if (children.Any(c => !deletedTogether.Contains(c)))
            return StructureErrors.DepartmentHasChildren(name);

        if (await _context.KPIs.IgnoreQueryFilters().AnyAsync(k => k.DepartmentId == departmentId && !k.IsDeleted, ct))
            return StructureErrors.DepartmentHasKpis(name);

        return null;
    }

    public async Task<Error?> CanDeleteJobTitleAsync(Guid jobTitleId, string name, CancellationToken ct)
    {
        if (await _context.Employees.IgnoreQueryFilters().AnyAsync(e => e.JobTitleId == jobTitleId && !e.IsDeleted
                && e.StatusId != EmployeeStatusIds.Terminated && e.StatusId != EmployeeStatusIds.Resigned, ct))
            return StructureErrors.JobTitleHasEmployees(name);

        if (await _context.KPIs.IgnoreQueryFilters().AnyAsync(k => k.JobTitleId == jobTitleId && !k.IsDeleted, ct))
            return StructureErrors.JobTitleHasKpis(name);

        return null;
    }

    public async Task<Error?> CanDeleteBranchAsync(Guid branchId, string name, CancellationToken ct)
    {
        if (await _context.Employees.IgnoreQueryFilters().AnyAsync(e => e.BranchId == branchId && !e.IsDeleted
                && e.StatusId != EmployeeStatusIds.Terminated && e.StatusId != EmployeeStatusIds.Resigned, ct))
            return StructureErrors.BranchHasEmployees(name);
        return null;
    }

    /// <summary>
    /// 7.1 (P9 decision: Code and SortOrder stay, the structure screen shows and edits them): a code for a row created
    /// without one, <c>{prefix}-{n}</c> with the first n not taken.
    /// </summary>
    public static string NextCode(string prefix, IEnumerable<string?> existing)
    {
        var taken = existing.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c!.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var n = taken.Count + 1; ; n++)
        {
            var code = $"{prefix}-{n:000}";
            if (!taken.Contains(code))
                return code;
        }
    }

    /// <summary>
    /// STR-04: walks up from the new parent; reaching <paramref name="departmentId"/> means a cycle (A→B→A).
    /// <paramref name="parentOf"/> holds every department of the organization with its parent after the change.
    /// </summary>
    public static Error? CheckParent(Guid departmentId, Guid? newParentId, IReadOnlyDictionary<Guid, Guid?> parentOf)
    {
        if (newParentId is not { } parent)
            return null;
        if (!parentOf.ContainsKey(parent))
            return StructureErrors.ParentNotFound;

        var seen = new HashSet<Guid>();
        for (Guid? current = parent; current is { } id; current = parentOf.GetValueOrDefault(id))
        {
            if (id == departmentId || !seen.Add(id))
                return StructureErrors.DepartmentCycle;
        }
        return null;
    }
}
