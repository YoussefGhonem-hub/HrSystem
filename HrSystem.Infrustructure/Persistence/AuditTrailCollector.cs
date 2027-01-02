using System.Globalization;
using System.Text.Json;
using HrSystem.Domain.Common;
using HrSystem.Domain.Entities.Attendance;
using HrSystem.Domain.Entities.Audit;
using HrSystem.Domain.Entities.Employee;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace HrSystem.Infrustructure.Persistence;

/// <summary>
/// Inspects the change tracker right before SaveChanges and writes an <see cref="AuditLog"/>
/// row for every create / update / delete / restore of an audited entity.
///
/// Audited modules:
///   - Employees:             Employee, EmployeeDocument, the employee's request limits (BUG-12)
///   - Attendance:            Attendance, EmployeeBiometric, the employee's own schedule (BUG-12)
///   - OrganizationSettings:  Organization, OrganizationPayrollSettings, Branch,
///                            BranchWorkSchedule, BranchHoliday, BranchAttendanceSetting,
///                            BranchCheckInPoint, BranchRequestSetting, Department, JobTitle,
///                            the request types offered, the type lists and attendance devices (BUG-12)
///   - Payroll (P7), Requests, Assets, Performance and Users/Roles (P9, STR-06)
///
/// A record that belongs to an employee is logged under the employee's branch (BUG-12), so an HR manager sees
/// the changes of their own branch's employees and no other.
/// </summary>
public static class AuditTrailCollector
{
    private const int MaxValueLength = 500;

    private static readonly Dictionary<Type, string> AuditedTypes = new()
    {
        [typeof(Employee)] = AuditModules.Employees,
        [typeof(EmployeeDocument)] = AuditModules.Employees,

        [typeof(Attendance)] = AuditModules.Attendance,
        [typeof(EmployeeBiometric)] = AuditModules.Attendance,

        [typeof(Organization)] = AuditModules.OrganizationSettings,
        [typeof(OrganizationPayrollSettings)] = AuditModules.OrganizationSettings,
        [typeof(Branch)] = AuditModules.OrganizationSettings,
        [typeof(BranchWorkSchedule)] = AuditModules.OrganizationSettings,
        [typeof(BranchHoliday)] = AuditModules.OrganizationSettings,
        [typeof(BranchAttendanceSetting)] = AuditModules.OrganizationSettings,
        [typeof(BranchCheckInPoint)] = AuditModules.OrganizationSettings,
        [typeof(BranchRequestSetting)] = AuditModules.OrganizationSettings,
        [typeof(Department)] = AuditModules.OrganizationSettings,
        [typeof(JobTitle)] = AuditModules.OrganizationSettings,
        // BUG-12 (QA API-051): an employee's schedule and grace change their lateness; their limits, what they may request;
        // the company's request types, type lists and devices, how everyone's requests and punches are handled.
        [typeof(EmployeeAttendancePolicy)] = AuditModules.Attendance,
        [typeof(EmployeeVacationLimit)] = AuditModules.Employees,
        [typeof(EmployeePermissionLimit)] = AuditModules.Employees,
        [typeof(EmployeeGlobalPermissionLimit)] = AuditModules.Employees,
        [typeof(TenantRequestTypeSetting)] = AuditModules.OrganizationSettings,
        [typeof(AttendanceDevice)] = AuditModules.OrganizationSettings,
        [typeof(VacationType)] = AuditModules.OrganizationSettings,
        [typeof(PermissionType)] = AuditModules.OrganizationSettings,
        [typeof(OvertimeType)] = AuditModules.OrganizationSettings,
        [typeof(TrainingType)] = AuditModules.OrganizationSettings,
        [typeof(MiscellaneousType)] = AuditModules.OrganizationSettings,
        [typeof(PersonalType)] = AuditModules.OrganizationSettings,
        [typeof(FeedbackType)] = AuditModules.OrganizationSettings,
        [typeof(AttendanceCorrectionType)] = AuditModules.OrganizationSettings,

        // STR-06 (P7): every payroll and loan change. Read by HrManagers only (no HR specialist: D-08).
        [typeof(HrSystem.Domain.Entities.Payroll.Salary)] = AuditModules.Payroll,
        [typeof(HrSystem.Domain.Entities.Payroll.SalaryAllowance)] = AuditModules.Payroll,
        [typeof(HrSystem.Domain.Entities.Payroll.SalaryDeduction)] = AuditModules.Payroll,
        [typeof(HrSystem.Domain.Entities.Payroll.Loan)] = AuditModules.Payroll,
        [typeof(HrSystem.Domain.Entities.Payroll.Payslip)] = AuditModules.Payroll,
        [typeof(HrSystem.Domain.Entities.Payroll.PayrollCycle)] = AuditModules.Payroll,
        [typeof(HrSystem.Domain.Entities.Payroll.BankExportProfile)] = AuditModules.Payroll,
        [typeof(HrSystem.Domain.Entities.Payroll.EndOfServicePolicy)] = AuditModules.Payroll,
        [typeof(HrSystem.Domain.Entities.Payroll.FinalSettlement)] = AuditModules.Payroll,

        // STR-06 (P9): request status changes and balances, assets, performance.
        [typeof(EmployeeRequest)] = AuditModules.Requests,
        [typeof(HrSystem.Domain.Entities.Leave.EmployeeLeaveBalance)] = AuditModules.Requests,
        [typeof(HrSystem.Domain.Entities.Lifecycle.EmployeeAsset)] = AuditModules.Assets,
        [typeof(HrSystem.Domain.Entities.Performance.Goal)] = AuditModules.Performance,
        [typeof(HrSystem.Domain.Entities.Performance.GoalMilestone)] = AuditModules.Performance,
        [typeof(HrSystem.Domain.Entities.Performance.KPI)] = AuditModules.Performance,
        [typeof(HrSystem.Domain.Entities.Performance.KPIEvaluation)] = AuditModules.Performance,
        [typeof(HrSystem.Domain.Entities.Performance.PerformanceReview)] = AuditModules.Performance,
    };

    /// <summary>
    /// STR-06: personal and bank identifiers. The change is recorded, the value is not (shown as "***").
    /// </summary>
    private static readonly string[] MaskedPropertyFragments =
    {
        "NationalId", "Passport", "Iban", "AccountNumber", "BankAccount", "SwiftCode"
    };

    private const string MaskedValue = "***";

    /// <summary>The account fields worth an audit row (no hashes, stamps, last login or counters).</summary>
    private static readonly HashSet<string> AuditedUserProperties = new(StringComparer.Ordinal)
    {
        nameof(HrSystem.Domain.Entities.Account.ApplicationUser.Email),
        nameof(HrSystem.Domain.Entities.Account.ApplicationUser.UserName),
        nameof(HrSystem.Domain.Entities.Account.ApplicationUser.FullName),
        nameof(HrSystem.Domain.Entities.Account.ApplicationUser.IsActive),
        nameof(HrSystem.Domain.Entities.Account.ApplicationUser.MustChangePassword),
        nameof(HrSystem.Domain.Entities.Account.ApplicationUser.BranchId),
        nameof(HrSystem.Domain.Entities.Account.ApplicationUser.EmployeeId),
        nameof(HrSystem.Domain.Entities.Account.ApplicationUser.LockoutEnd),
        nameof(HrSystem.Domain.Entities.Account.ApplicationUser.PhoneNumber)
    };

    /// <summary>Bookkeeping columns that are never reported as user-visible changes.</summary>
    private static readonly HashSet<string> IgnoredProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        nameof(BaseEntity.Id),
        nameof(BaseEntity.TenantId),
        nameof(BaseEntity.CreatedDate),
        nameof(BaseEntity.CreatedBy),
        nameof(BaseEntity.ModifiedBy),
        nameof(BaseEntity.ModifiedDate),
        nameof(BaseEntity.IsDeleted),
        nameof(BaseEntity.DeletedDate),
        nameof(BaseEntity.DeletedBy),
        "RowVersion",
        "ConcurrencyStamp",
        // BUG-12: a device's last punch time moves on every punch; it is not a change to the device.
        nameof(AttendanceDevice.LastUsedAt)
    };

    /// <summary>Sensitive / bulky columns whose values must never be written to the trail.</summary>
    private static readonly string[] RedactedPropertyFragments =
    {
        "Password", "Hash", "Template", "Base64", "Secret", "Token"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    public static bool IsAudited(Type clrType) => AuditedTypes.ContainsKey(clrType)
        || clrType == typeof(HrSystem.Domain.Entities.Account.ApplicationUser);

    /// <summary>
    /// Must be called AFTER the soft-delete conversion (Deleted -> Modified + IsDeleted) and
    /// BEFORE the base SaveChanges so the audit rows are persisted in the same transaction.
    /// </summary>
    public static void Collect(DbContext context)
    {
        var entries = context.ChangeTracker.Entries<BaseEntity>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted
                        && AuditedTypes.ContainsKey(e.Metadata.ClrType))
            .ToList();
        var userEntries = context.ChangeTracker.Entries<HrSystem.Domain.Entities.Account.ApplicationUser>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .ToList();
        var roleEntries = context.ChangeTracker.Entries<Microsoft.AspNetCore.Identity.IdentityUserRole<Guid>>()
            .Where(e => e.State is EntityState.Added or EntityState.Deleted)
            .ToList();

        if (entries.Count == 0 && userEntries.Count == 0 && roleEntries.Count == 0)
            return;

        var now = DateTimeOffset.UtcNow;
        var userId = CurrentUser.Id;
        var userName = SafeUserName();
        var ip = SafeIpAddress();

        var logs = new List<AuditLog>();
        CollectAccounts(context, userEntries, roleEntries, logs, now, userId, userName, ip);
        var employeeLabels = PrefetchEmployeeLabels(context, entries);
        var employeeBranches = PrefetchEmployeeBranches(context, entries);

        foreach (var entry in entries)
        {
            var log = BuildLog(context, entry, now, userId, userName, ip, employeeLabels, employeeBranches);
            if (log != null)
                logs.Add(log);
        }

        if (logs.Count > 0)
            context.Set<AuditLog>().AddRange(logs);
    }

    private static AuditLog? BuildLog(
        DbContext context,
        EntityEntry<BaseEntity> entry,
        DateTimeOffset now,
        Guid? userId,
        string? userName,
        string? ip,
        IReadOnlyDictionary<Guid, string> employeeLabels,
        IReadOnlyDictionary<Guid, Guid?> employeeBranches)
    {
        var entity = entry.Entity;
        var clrType = entry.Metadata.ClrType;
        var module = AuditedTypes[clrType];
        var owner = OwnerEmployeeId(entry);
        var branchId = owner.HasValue && employeeBranches.TryGetValue(owner.Value, out var ownerBranch) && ownerBranch.HasValue
            ? ownerBranch
            : entity.BranchId;

        string action;
        List<AuditFieldChange> changes;

        if (entry.State == EntityState.Deleted)
        {
            // Hard delete (entities that are not soft-deletable).
            action = AuditActions.Deleted;
            changes = new List<AuditFieldChange>();
        }
        else if (entry.State == EntityState.Added)
        {
            action = AuditActions.Created;
            changes = entry.Properties
                .Where(p => IsReportable(p.Metadata.Name) && p.CurrentValue != null)
                .Select(p => new AuditFieldChange(p.Metadata.Name, null, Format(p.Metadata.Name, p.CurrentValue)))
                .ToList();
        }
        else
        {
            var isDeletedProp = entry.Property(nameof(BaseEntity.IsDeleted));
            var wasDeleted = isDeletedProp.OriginalValue is true;
            var isDeleted = isDeletedProp.CurrentValue is true;

            if (!wasDeleted && isDeleted)
            {
                action = AuditActions.Deleted;
                changes = new List<AuditFieldChange>();
            }
            else if (wasDeleted && !isDeleted)
            {
                action = AuditActions.Restored;
                changes = new List<AuditFieldChange>();
            }
            else
            {
                action = AuditActions.Updated;
                changes = entry.Properties
                    .Where(p => p.IsModified
                                && IsReportable(p.Metadata.Name)
                                && !Equals(p.OriginalValue, p.CurrentValue)
                                && !(p.Metadata.ClrType == typeof(string) && string.IsNullOrEmpty(p.OriginalValue as string) && string.IsNullOrEmpty(p.CurrentValue as string)))
                    .Select(p => new AuditFieldChange(
                        p.Metadata.Name,
                        Format(p.Metadata.Name, p.OriginalValue),
                        Format(p.Metadata.Name, p.CurrentValue)))
                    .ToList();

                // Nothing user-visible changed (e.g. only ModifiedDate touched) -> no audit row.
                if (changes.Count == 0)
                    return null;
            }
        }

        return new AuditLog
        {
            TenantId = entity.TenantId,
            BranchId = branchId,
            CreatedDate = now,
            CreatedBy = userId,
            Module = module,
            EntityName = clrType.Name,
            EntityId = entity.Id,
            EntityDisplay = Truncate(Describe(context, entity, employeeLabels), 300),
            Action = action,
            ChangesJson = changes.Count > 0 ? JsonSerializer.Serialize(changes, JsonOptions) : null,
            ChangedFieldsCount = changes.Count,
            UserId = userId,
            UserName = userName,
            IpAddress = ip,
            Timestamp = now
        };
    }

    private static bool IsReportable(string propertyName)
    {
        if (IgnoredProperties.Contains(propertyName))
            return false;

        return !RedactedPropertyFragments.Any(f => propertyName.Contains(f, StringComparison.OrdinalIgnoreCase));
    }

    private static string? Format(string propertyName, object? value)
    {
        if (value == null)
            return null;

        if (MaskedPropertyFragments.Any(f => propertyName.Contains(f, StringComparison.OrdinalIgnoreCase)))
            return MaskedValue;

        var text = value switch
        {
            byte[] => "[binary]",
            DateTimeOffset dto => dto.ToString("O", CultureInfo.InvariantCulture),
            DateTime dt => dt.ToString("O", CultureInfo.InvariantCulture),
            DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TimeSpan ts => ts.ToString("c", CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString()
        };

        return Truncate(text, MaxValueLength);
    }

    private static string? Truncate(string? text, int max)
    {
        if (text == null) return null;
        return text.Length <= max ? text : text[..max] + "…";
    }

    /// <summary>
    /// STR-06: account changes (Identity entities are not <see cref="BaseEntity"/>): the listed fields of a user,
    /// and every role added to or removed from a user.
    /// </summary>
    private static void CollectAccounts(
        DbContext context,
        List<EntityEntry<HrSystem.Domain.Entities.Account.ApplicationUser>> users,
        List<EntityEntry<Microsoft.AspNetCore.Identity.IdentityUserRole<Guid>>> roles,
        List<AuditLog> logs, DateTimeOffset now, Guid? userId, string? userName, string? ip)
    {
        foreach (var entry in users)
        {
            var user = entry.Entity;
            string action;
            List<AuditFieldChange> changes;
            if (entry.State == EntityState.Added)
            {
                action = AuditActions.Created;
                changes = entry.Properties
                    .Where(p => AuditedUserProperties.Contains(p.Metadata.Name) && p.CurrentValue != null)
                    .Select(p => new AuditFieldChange(p.Metadata.Name, null, Format(p.Metadata.Name, p.CurrentValue)))
                    .ToList();
            }
            else if (entry.State == EntityState.Deleted)
            {
                action = AuditActions.Deleted;
                changes = new List<AuditFieldChange>();
            }
            else
            {
                action = AuditActions.Updated;
                changes = entry.Properties
                    .Where(p => p.IsModified && AuditedUserProperties.Contains(p.Metadata.Name)
                                && !Equals(p.OriginalValue, p.CurrentValue))
                    .Select(p => new AuditFieldChange(p.Metadata.Name, Format(p.Metadata.Name, p.OriginalValue), Format(p.Metadata.Name, p.CurrentValue)))
                    .ToList();
                if (changes.Count == 0)
                    continue; // a login (LastLogin), a token or a password stamp: no row
            }

            logs.Add(AccountLog(user.OrganizationId, user.BranchId, nameof(HrSystem.Domain.Entities.Account.ApplicationUser), user.Id,
                user.UserName ?? user.Email, action, changes, now, userId, userName, ip));
        }

        if (roles.Count == 0)
            return;

        var roleNames = context.Set<HrSystem.Domain.Entities.Account.ApplicationRole>().Local
            .ToDictionary(r => r.Id, r => r.Name);
        foreach (var entry in roles)
        {
            var link = entry.Entity;
            var account = context.Set<HrSystem.Domain.Entities.Account.ApplicationUser>().Local.FirstOrDefault(u => u.Id == link.UserId)
                ?? SafeFindUser(context, link.UserId);
            if (account == null)
                continue;
            if (!roleNames.TryGetValue(link.RoleId, out var roleName))
                roleName = SafeRoleName(context, link.RoleId);

            var added = entry.State == EntityState.Added;
            logs.Add(AccountLog(account.OrganizationId, account.BranchId, "UserRole", link.UserId, account.UserName ?? account.Email,
                added ? AuditActions.Created : AuditActions.Deleted,
                new List<AuditFieldChange> { new("Role", added ? null : roleName, added ? roleName : null) },
                now, userId, userName, ip));
        }
    }

    private static AuditLog AccountLog(Guid tenantId, Guid? branchId, string entityName, Guid entityId, string? display,
        string action, List<AuditFieldChange> changes, DateTimeOffset now, Guid? userId, string? userName, string? ip) => new()
    {
        TenantId = tenantId,
        BranchId = branchId,
        CreatedDate = now,
        CreatedBy = userId,
        Module = AuditModules.Users,
        EntityName = entityName,
        EntityId = entityId,
        EntityDisplay = Truncate(display, 300),
        Action = action,
        ChangesJson = changes.Count > 0 ? JsonSerializer.Serialize(changes, JsonOptions) : null,
        ChangedFieldsCount = changes.Count,
        UserId = userId,
        UserName = userName,
        IpAddress = ip,
        Timestamp = now
    };

    private static HrSystem.Domain.Entities.Account.ApplicationUser? SafeFindUser(DbContext context, Guid id)
    {
        try
        {
            return context.Set<HrSystem.Domain.Entities.Account.ApplicationUser>().IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefault(u => u.Id == id);
        }
        catch
        {
            return null;
        }
    }

    private static string? SafeRoleName(DbContext context, Guid id)
    {
        try
        {
            return context.Set<HrSystem.Domain.Entities.Account.ApplicationRole>().AsNoTracking()
                .Where(r => r.Id == id).Select(r => r.Name).FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Best-effort human readable label for the audited record.</summary>
    private static string Describe(DbContext context, BaseEntity entity, IReadOnlyDictionary<Guid, string> employeeLabels)
    {
        switch (entity)
        {
            case Employee e:
                return $"{e.EmployeeCode} - {e.FullNameEn}".Trim(' ', '-');
            case Attendance a:
                var who = a.Employee != null
                    ? $"{a.Employee.EmployeeCode} - {a.Employee.FullNameEn}"
                    : employeeLabels.GetValueOrDefault(a.EmployeeId) ?? a.EmployeeId.ToString();
                return $"{who} @ {a.Date:yyyy-MM-dd}";
            case EmployeeBiometric b:
                return b.EmployeeId.ToString();
            case EmployeeDocument d:
                return ReadString(d, "DocumentName") ?? ReadString(d, "FileName") ?? d.EmployeeId.ToString();
            case Organization o:
                return o.NameEn;
            case Branch br:
                return ReadString(br, "NameEn") ?? ReadString(br, "Name") ?? br.Id.ToString();
            case Department dep:
                return dep.NameEn;
            case JobTitle jt:
                return jt.TitleEn;
            case BranchHoliday h:
                return $"{ReadString(h, "NameEn") ?? ReadString(h, "Name") ?? "Holiday"} ({h.Date:yyyy-MM-dd})";
            case BranchWorkSchedule ws:
                return $"{ReadString(ws, "Name") ?? ReadString(ws, "NameEn") ?? "Work schedule"} ({ws.StartTime:hh\\:mm}-{ws.EndTime:hh\\:mm})";
            case BranchAttendanceSetting bas:
                return $"Attendance settings (branch {bas.BranchId})";
            case BranchCheckInPoint cp:
                return ReadString(cp, "Name") ?? ReadString(cp, "NameEn") ?? cp.Id.ToString();
            case BranchRequestSetting rs:
                return $"Request settings (branch {rs.BranchId})";
            case OrganizationPayrollSettings ps:
                return $"Payroll settings ({ps.CycleType})";
            case EmployeeRequest r:
                return $"{employeeLabels.GetValueOrDefault(r.EmployeeId) ?? r.EmployeeId.ToString()} ({ReadString(r, "RequestNumber") ?? r.Status.ToString()})";
            case HrSystem.Domain.Entities.Leave.EmployeeLeaveBalance lb:
                return $"{employeeLabels.GetValueOrDefault(lb.EmployeeId) ?? lb.EmployeeId.ToString()} leave balance";
            case HrSystem.Domain.Entities.Lifecycle.EmployeeAsset asset:
                return ReadString(asset, "AssetName") ?? ReadString(asset, "Name") ?? ReadString(asset, "NameEn") ?? asset.Id.ToString();
            case HrSystem.Domain.Entities.Performance.Goal g:
                return ReadString(g, "Title") ?? ReadString(g, "TitleEn") ?? g.Id.ToString();
            case HrSystem.Domain.Entities.Performance.KPI k:
                return ReadString(k, "NameEn") ?? ReadString(k, "Name") ?? k.Id.ToString();
            case EmployeeAttendancePolicy p:
                return $"{employeeLabels.GetValueOrDefault(p.EmployeeId) ?? p.EmployeeId.ToString()} attendance schedule";
            case EmployeeVacationLimit or EmployeePermissionLimit or EmployeeGlobalPermissionLimit:
                var limitOwner = OwnerEmployeeId(entity);
                return $"{(limitOwner.HasValue ? employeeLabels.GetValueOrDefault(limitOwner.Value) ?? limitOwner.Value.ToString() : entity.Id.ToString())} request limits";
            case TenantRequestTypeSetting ts:
                return ts.DisplayNameEn ?? $"Request type {ts.RequestTypeId}";
            case AttendanceDevice device:
                return device.Name;
            default:
                // BUG-12: the type lists (vacation, permission, overtime ... types) carry their English name.
                return ReadString(entity, "NameEn") ?? entity.Id.ToString();
        }
    }

    /// <summary>BUG-12: the employee a record belongs to (its EmployeeId), or null for the employee record itself and non-employee data.</summary>
    private static Guid? OwnerEmployeeId(object entity)
    {
        if (entity is Employee)
            return null;
        var value = entity.GetType().GetProperty("EmployeeId")?.GetValue(entity);
        return value is Guid id && id != Guid.Empty ? id : null;
    }

    private static Guid? OwnerEmployeeId(EntityEntry<BaseEntity> entry) => OwnerEmployeeId(entry.Entity);

    /// <summary>
    /// BUG-12: the branch of every employee that owns a record saved in this batch, in one query (tracked employees
    /// first). The audit row takes the employee's branch, not the branch of whoever made the change.
    /// </summary>
    private static Dictionary<Guid, Guid?> PrefetchEmployeeBranches(DbContext context, List<EntityEntry<BaseEntity>> entries)
    {
        var branches = context.ChangeTracker.Entries<Employee>()
            .Select(x => x.Entity)
            .GroupBy(x => x.Id)
            .ToDictionary(g => g.Key, g => g.First().BranchId);

        var missing = entries
            .Select(OwnerEmployeeId)
            .Where(id => id.HasValue && !branches.ContainsKey(id.Value))
            .Select(id => id!.Value)
            .Distinct()
            .ToList();
        if (missing.Count == 0)
            return branches;

        try
        {
            foreach (var chunk in missing.Chunk(1000))
            {
                var rows = context.Set<Employee>()
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(x => chunk.Contains(x.Id))
                    .Select(x => new { x.Id, x.BranchId })
                    .ToList();
                foreach (var row in rows)
                    branches[row.Id] = row.BranchId;
            }
        }
        catch
        {
            // Best effort: the row keeps the record's own branch.
        }

        return branches;
    }

    /// <summary>
    /// DATA-16: the labels of every employee whose attendance is saved in this batch, in one query
    /// (tracked employees first), instead of one query per row inside SaveChanges.
    /// </summary>
    private static Dictionary<Guid, string> PrefetchEmployeeLabels(DbContext context, List<EntityEntry<BaseEntity>> entries)
    {
        var labels = context.ChangeTracker.Entries<Employee>()
            .Select(x => x.Entity)
            .GroupBy(x => x.Id)
            .ToDictionary(g => g.Key, g => $"{g.First().EmployeeCode} - {g.First().FullNameEn}");

        var missing = entries
            .Select(e => e.Entity switch
            {
                Attendance a when a.Employee == null => a.EmployeeId,
                EmployeeRequest r => r.EmployeeId,
                HrSystem.Domain.Entities.Leave.EmployeeLeaveBalance lb => lb.EmployeeId,
                EmployeeAttendancePolicy or EmployeeVacationLimit or EmployeePermissionLimit or EmployeeGlobalPermissionLimit
                    => OwnerEmployeeId(e.Entity),
                _ => (Guid?)null
            })
            .Where(id => id.HasValue && !labels.ContainsKey(id.Value))
            .Select(id => id!.Value)
            .Distinct()
            .ToList();
        if (missing.Count == 0)
            return labels;

        try
        {
            foreach (var chunk in missing.Chunk(1000))
            {
                var rows = context.Set<Employee>()
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(x => chunk.Contains(x.Id))
                    .Select(x => new { x.Id, x.EmployeeCode, x.FirstNameEn, x.LastNameEn })
                    .ToList();
                foreach (var row in rows)
                    labels[row.Id] = $"{row.EmployeeCode} - {row.FirstNameEn} {row.LastNameEn}";
            }
        }
        catch
        {
            // Best effort: the label falls back to the employee id.
        }

        return labels;
    }

    private static string? ReadString(object entity, string propertyName)
    {
        var prop = entity.GetType().GetProperty(propertyName);
        if (prop == null || prop.PropertyType != typeof(string))
            return null;

        var value = prop.GetValue(entity) as string;
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static string? SafeUserName()
    {
        try
        {
            var name = CurrentUser.Name;
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch
        {
            return null;
        }
    }

    private static string? SafeIpAddress()
    {
        try
        {
            var http = CurrentUser.HttpContextAccessor?.HttpContext;
            if (http == null) return null;

            var forwarded = http.Request?.Headers["X-Forwarded-For"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(forwarded))
                return forwarded.Split(',')[0].Trim();

            return http.Connection?.RemoteIpAddress?.ToString();
        }
        catch
        {
            return null;
        }
    }

    public sealed record AuditFieldChange(string Field, string? OldValue, string? NewValue);

    /// <summary>
    /// An audit row for a change made outside the change tracker (a set-based ExecuteUpdate that must stay atomic,
    /// such as marking a payslip paid). Add it to the context and save it in the same transaction.
    /// </summary>
    public static AuditLog Manual(
        string module, string entityName, Guid entityId, Guid tenantId, Guid? branchId, string action,
        string? display, params AuditFieldChange[] changes)
    {
        var now = DateTimeOffset.UtcNow;
        var userId = CurrentUser.Id;
        return new AuditLog
        {
            TenantId = tenantId,
            BranchId = branchId,
            CreatedDate = now,
            CreatedBy = userId,
            Module = module,
            EntityName = entityName,
            EntityId = entityId,
            EntityDisplay = Truncate(display, 300),
            Action = action,
            ChangesJson = changes.Length > 0 ? JsonSerializer.Serialize(changes, JsonOptions) : null,
            ChangedFieldsCount = changes.Length,
            UserId = userId,
            UserName = SafeUserName(),
            IpAddress = SafeIpAddress(),
            Timestamp = now
        };
    }
}
