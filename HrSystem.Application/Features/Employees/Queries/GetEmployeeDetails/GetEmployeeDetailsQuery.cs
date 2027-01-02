using System;
using System.Collections.Generic;
using System.Linq;
using ErrorOr;
using HrSystem.Application.Features.Employees.Commands;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Application.Features.Employees.Common;
using HrSystem.Application.Common.Security;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Payroll.Common;
using HrSystem.Application.Features.Payroll.Commands.ConfigureEmployeePayroll;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Storage.AWS3.Services;

namespace HrSystem.Application.Features.Employees.Queries.GetEmployeeDetails;

public record GetEmployeeDetailsQuery(Guid EmployeeId, int AttendanceRecentCount = 10)
    : IRequest<ErrorOr<GenericResponse<EmployeeDetailsDto>>>;

public class GetEmployeeDetailsQueryHandler : IRequestHandler<GetEmployeeDetailsQuery, ErrorOr<GenericResponse<EmployeeDetailsDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly IStorageService _storageService;
    private readonly IClock _clock;

    public GetEmployeeDetailsQueryHandler(ApplicationDbContext context, IStorageService storageService, IClock clock)
    {
        _context = context;
        _storageService = storageService;
        _clock = clock;
    }

    public async Task<ErrorOr<GenericResponse<EmployeeDetailsDto>>> Handle(GetEmployeeDetailsQuery request, CancellationToken cancellationToken)
    {
        var employee = await GetEmployeeAsync(request.EmployeeId, cancellationToken);
        if (employee is null)
        {
            return Error.NotFound(description: "Employee not found");
        }

        // SEC-13/26: out-of-scope records look like missing ones.
        if (!await EmployeeScope.CanViewAsync(_context, employee, cancellationToken))
        {
            return Error.NotFound(description: "Employee not found");
        }

        var isSelf = Actor.IsSelf(employee.Id);
        if (!CurrentUser.IsSuperAdmin && !isSelf && await EmployeeEditAuthorizationGuard.IsAdminProfileAsync(_context, employee.UserId, cancellationToken))
        {
            return Error.Forbidden("Employee.AdminProfileViewForbidden", "You are not allowed to view admin profiles.");
        }

        // D-08: salary and bank details only for HRM and above, or the employee themselves.
        var canSeePayroll = isSelf || Actor.IsHrManagerOrAbove;
        // National ID, passport, date of birth, documents and assets: HR staff or the employee themselves.
        var canSeePersonal = isSelf || Actor.IsHrStaff;

        var payroll = canSeePayroll ? await GetEmployeePayrollDetailsAsync(employee.Id, employee.TenantId, employee.BranchId, cancellationToken) : null;
        var payrollHistory = canSeePayroll ? await GetPayrollHistoryAsync(request.EmployeeId, cancellationToken) : new List<EmployeePayslipHistoryItemDto>();
        var attendance = await GetAttendanceConfigurationAsync(employee, cancellationToken);
        var attendanceHistory = await GetAttendanceHistoryAsync(request.EmployeeId, request.AttendanceRecentCount, cancellationToken);
        var documents = canSeePersonal ? await GetEmployeeDocumentsAsync(request.EmployeeId, cancellationToken) : new List<EmployeeDocumentGroupDetailsDto>();
        var assets = canSeePersonal ? await GetEmployeeAssetsAsync(request.EmployeeId, cancellationToken) : new List<EmployeeAssetDetailsDto>();
        var balanceSnapshot = await GetEmployeeBalanceSnapshotAsync(request.EmployeeId, cancellationToken);

        if (payroll is null)
        {
            payroll = new EmployeePayrollDetailsDto();
        }
        payroll.PayrollHistory = payrollHistory;

        if (attendance is null)
        {
            attendance = new EmployeeAttendanceDetailsDto();
        }
        attendance.AttendanceHistory = attendanceHistory;

        var personalInfo = await MapPersonalInfoAsync(employee, cancellationToken);
        if (!canSeePersonal)
        {
            personalInfo.NationalId = string.Empty;
            personalInfo.PassportNumber = null;
            personalInfo.DateOfBirth = default;
        }

        var dto = new EmployeeDetailsDto
        {
            PersonalInfo = personalInfo,
            JobInfo = await MapJobInfoAsync(employee, cancellationToken),
            Payroll = payroll,
            Attendance = attendance,
            Documents = documents,
            Assets = assets,
            Balances = balanceSnapshot
        };

        return new GenericResponse<EmployeeDetailsDto>
        {
            Success = true,
            Message = "Employee details retrieved successfully",
            Data = dto
        };
    }

    private async Task<HrSystem.Domain.Entities.Employee.Employee?> GetEmployeeAsync(Guid employeeId, CancellationToken cancellationToken)
    {
        var employee = await _context.Employees
            .Include(e => e.Status)
            .FirstOrDefaultAsync(e => e.Id == employeeId, cancellationToken);

        return employee;
    }

    private async Task<EmployeePersonalInfoDetailsDto> MapPersonalInfoAsync(HrSystem.Domain.Entities.Employee.Employee employee, CancellationToken cancellationToken)
    {
        var profileUrl = await ResolveProfileImageUrl(employee.ProfilePictureUrl, cancellationToken);
        var roles = await GetRolesAsync(employee.UserId, cancellationToken);

        return new EmployeePersonalInfoDetailsDto
        {
            FirstNameAr = employee.FirstNameAr,
            LastNameAr = employee.LastNameAr,
            FirstNameEn = employee.FirstNameEn,
            LastNameEn = employee.LastNameEn,
            ProfilePictureUrl = profileUrl,
            Roles = roles,
            NationalId = employee.NationalId,
            PassportNumber = employee.PassportNumber,
            DateOfBirth = employee.DateOfBirth,
            GenderId = employee.GenderId,
            MaritalStatusId = employee.MaritalStatusId,
            Email = employee.Email,
            PhoneNumber = employee.PhoneNumber,
            MobileNumber = employee.MobileNumber,
            AddressAr = employee.AddressAr,
            AddressEn = employee.AddressEn,
            City = employee.City,
            Country = employee.Country
        };
    }

    private async Task<List<EmployeeRoleDto>> GetRolesAsync(Guid? userId, CancellationToken cancellationToken)
    {
        if (!userId.HasValue)
        {
            return new List<EmployeeRoleDto>();
        }

        var roles = await _context.UserRoles
            .Where(ur => ur.UserId == userId.Value)
            .Join(_context.Roles,
                ur => ur.RoleId,
                r => r.Id,
                (ur, r) => new EmployeeRoleDto
                {
                    Id = r.Id,
                    NameEn = r.Name ?? string.Empty,
                    NameAr = r.DisplayName ?? r.Name
                })
            .ToListAsync(cancellationToken);

        return roles;
    }


    private async Task<string?> ResolveProfileImageUrl(string? storedValue, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(storedValue)) return null;
        if (storedValue.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return storedValue;

        try
        {
            var url = await _storageService.DownloadFileUrl(storedValue, cancellationToken);
            return string.IsNullOrWhiteSpace(url) ? storedValue : url;
        }
        catch
        {
            // If presign fails, return stored key to avoid blocking the response
            return storedValue;
        }
    }

    private async Task<EmployeeJobInfoDetailsDto> MapJobInfoAsync(HrSystem.Domain.Entities.Employee.Employee employee, CancellationToken cancellationToken)
    {
        Guid? roleId = null;
        string? roleNameEn = null;
        string? roleNameAr = null;

        if (employee.UserId.HasValue)
        {
            var userRole = await _context.UserRoles
                .Where(ur => ur.UserId == employee.UserId.Value)
                .Join(_context.Roles,
                    ur => ur.RoleId,
                    r => r.Id,
                    (ur, r) => r)
                .FirstOrDefaultAsync(cancellationToken);

            if (userRole != null)
            {
                roleId = userRole.Id;
                roleNameEn = userRole.Name ?? string.Empty;
                roleNameAr = userRole.DisplayName ?? userRole.Name;
            }
        }

        return new EmployeeJobInfoDetailsDto
        {
            EmployeeCode = employee.EmployeeCode,
            StatusId = employee.StatusId,
            EmploymentStatusNameEn = employee.Status?.NameEn ?? string.Empty,
            EmploymentStatusNameAr = employee.Status?.NameAr ?? string.Empty,
            DepartmentId = employee.DepartmentId,
            JobTitleId = employee.JobTitleId,
            DirectManagerId = employee.DirectManagerId,
            BranchId = employee.BranchId,
            ContractTypeId = employee.ContractTypeId,
            HiringDate = employee.HiringDate,
            ProbationPeriodMonths = employee.ProbationPeriodMonths,
            RoleId = roleId,
            RoleNameEn = roleNameEn,
            RoleNameAr = roleNameAr
        };
    }

    private async Task<EmployeePayrollDetailsDto?> GetEmployeePayrollDetailsAsync(Guid employeeId, Guid tenantId, Guid? branchId, CancellationToken cancellationToken)
    {
        var salary = await _context.Salaries
            .Include(s => s.Allowances)
            .Include(s => s.Deductions)
            .Where(s => s.EmployeeId == employeeId && s.IsCurrent)
            .OrderByDescending(s => s.EffectiveDate)
            .FirstOrDefaultAsync(cancellationToken);

        if (salary is null)
        {
            return null;
        }

        var activeAllowances = salary.Allowances.Where(a => !a.IsDeleted).ToList();
        var activeDeductions = salary.Deductions.Where(d => !d.IsDeleted).ToList();

        // QA Web-021 / BUG-18: the payroll engine's full month (tax, insurance within the year's limits, the
        // configured deductions), so the record shows what a payslip with no absence would pay.
        var (month, warnings) = await PayrollRunContext.ContractMonthAsync(
            _context, tenantId, branchId, salary, _clock.UtcNow.Year, cancellationToken);

        var dto = new EmployeePayrollDetailsDto
        {
            BasicSalary = salary.BasicSalary,
            GrossSalary = month.GrossSalary,
            SocialInsuranceEmployee = month.SocialInsuranceEmployee,
            IncomeTax = month.IncomeTax,
            TotalDeductions = month.TotalDeductions,
            NetSalary = month.NetSalary,
            Warnings = warnings,
            EffectiveDate = salary.EffectiveDate,
            Currency = salary.Currency,
            IncludeSocialInsurance = salary.IsSocialInsuranceEnabled,
            SocialInsuranceEmployeeRate = salary.SocialInsuranceEmployeeRate,
            SocialInsuranceEmployerRate = salary.SocialInsuranceEmployerRate,
            PaymentMethod = salary.PaymentMethod,
            BankInfo = BuildBankInfoPayload(
                salary.BankName,
                salary.BankBranch,
                salary.BankAccountNumber,
                salary.BankIban,
                salary.BankSwiftCode),
            Notes = salary.Notes,
            OvertimeMultiplier = salary.OvertimeMultiplier,
            Allowances = activeAllowances
                .Select(a => new PayrollAllowancePayload { NameAr = a.NameAr, NameEn = a.NameEn, Description = a.Description, IsTaxable = a.IsTaxable, IsSubjectToInsurance = a.IsSubjectToInsurance, IncludeInEndOfService = a.IncludeInEndOfService, Amount = a.Amount, IsPercentage = a.IsPercentage, PercentageValue = a.PercentageValue })
                .ToList(),
            Deductions = activeDeductions
                .Select(d => new PayrollDeductionPayload { NameAr = d.NameAr, NameEn = d.NameEn, Description = d.Description, IsRecurring = d.IsRecurring, Amount = d.Amount, IsPercentage = d.IsPercentage, PercentageValue = d.PercentageValue })
                .ToList()
        };

        return dto;
    }

    private async Task<List<EmployeePayslipHistoryItemDto>> GetPayrollHistoryAsync(Guid employeeId, CancellationToken cancellationToken)
    {
        return await _context.Payslips
            .Include(p => p.PayrollCycle)
            .Where(p => p.EmployeeId == employeeId)
            .OrderByDescending(p => p.PayrollCycle.Year)
            .ThenByDescending(p => p.PayrollCycle.Month)
            .ThenByDescending(p => p.GeneratedDate)
            .Take(12)
            .Select(p => new EmployeePayslipHistoryItemDto
            {
                PayslipId = p.Id,
                CycleName = p.PayrollCycle.CycleName,
                Year = p.PayrollCycle.Year,
                Month = p.PayrollCycle.Month,
                GrossSalary = p.GrossSalary,
                TotalDeductions = p.TotalDeductions,
                NetSalary = p.NetSalary,
                Status = p.IsPaid ? "Paid" : "Processing",
                GeneratedDate = p.GeneratedDate,
                PaidDate = p.PaidDate
            })
            .ToListAsync(cancellationToken);
    }

    private static PayrollBankInfoPayload? BuildBankInfoPayload(
        string? bankName,
        string? bankBranch,
        string? accountNumber,
        string? iban,
        string? swiftCode)
    {
        var hasBankInfo = !string.IsNullOrWhiteSpace(bankName)
            || !string.IsNullOrWhiteSpace(bankBranch)
            || !string.IsNullOrWhiteSpace(accountNumber)
            || !string.IsNullOrWhiteSpace(iban)
            || !string.IsNullOrWhiteSpace(swiftCode);

        if (!hasBankInfo)
        {
            return null;
        }

        return new PayrollBankInfoPayload { BankName = bankName, BankBranch = bankBranch, AccountNumber = accountNumber, Iban = iban, SwiftCode = swiftCode };
    }

    private async Task<EmployeeAttendanceDetailsDto?> GetAttendanceConfigurationAsync(HrSystem.Domain.Entities.Employee.Employee employee, CancellationToken cancellationToken)
    {
        // ATT-09 (D-14): the employee passed EmployeeScope above.
        var policy = await _context.EmployeeAttendancePolicies
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.EmployeeId == employee.Id, cancellationToken);
        var branch = await AttendanceMetricsCalculator.LoadScheduleAsync(_context, employee.BranchId, cancellationToken);

        var dto = new EmployeeAttendanceDetailsDto
        {
            BranchSchedule = branch is null ? null : new EmployeeBranchScheduleDto
            {
                StartTime = EmployeeAttendancePolicyInput.Clock(branch.StartTime),
                EndTime = EmployeeAttendancePolicyInput.Clock(branch.EndTime),
                WorkDays = EmployeeAttendancePolicyInput.DaysOf(branch).ToList(),
                GracePeriodLateMinutes = branch.GracePeriodLate is { } late ? (int)late.TotalMinutes : null,
                GracePeriodEarlyLeaveMinutes = branch.GracePeriodEarlyLeave is { } early ? (int)early.TotalMinutes : null,
            }
        };
        if (policy is null)
            return dto;

        dto.HasPolicy = true;
        dto.IsActive = policy.IsActive;
        dto.StartTime = EmployeeAttendancePolicyInput.Clock(policy.StartTime);
        dto.EndTime = EmployeeAttendancePolicyInput.Clock(policy.EndTime);
        dto.WorkDays = EmployeeAttendancePolicyInput.DaysOf(policy).ToList();
        dto.GracePeriodLateMinutes = policy.GracePeriodLateMinutes;
        dto.GracePeriodEarlyLeaveMinutes = policy.GracePeriodEarlyLeaveMinutes;
        dto.LegacyWorkShift = policy.LegacyWorkShift;
        dto.LegacyWorkDays = policy.LegacyWorkDays;
        dto.LegacyGracePeriod = policy.LegacyGracePeriod;
        return dto;
    }

    private async Task<List<EmployeeAttendanceHistoryItemDto>> GetAttendanceHistoryAsync(Guid employeeId, int count, CancellationToken cancellationToken)
    {
        if (count <= 0)
        {
            count = 10;
        }

        return await _context.Attendances
            .AsNoTracking()
            .Where(a => a.EmployeeId == employeeId)
            .OrderByDescending(a => a.Date)
            .ThenByDescending(a => a.CheckInTime)
            .Take(count)
            .Select(a => new EmployeeAttendanceHistoryItemDto
            {
                Id = a.Id,
                Date = a.Date,
                CheckInTime = a.CheckInTime,
                CheckOutTime = a.CheckOutTime,
                StatusId = a.StatusId,
                StatusNameEn = a.CheckInTime.HasValue != a.CheckOutTime.HasValue ? "Incomplete" : a.Status.NameEn,
                StatusNameAr = a.CheckInTime.HasValue != a.CheckOutTime.HasValue ? "غير مكتمل" : a.Status.NameAr,
                WorkedHours = a.WorkedHours,
                OvertimeHours = a.OvertimeHours,
                IsLate = a.IsLate
            })
            .ToListAsync(cancellationToken);
    }

    private async Task<EmployeeBalanceSnapshotDto> GetEmployeeBalanceSnapshotAsync(Guid employeeId, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;

        var snapshot = new EmployeeBalanceSnapshotDto
        {
            VacationYear = now.Year,
            PermissionYear = now.Year,
            PermissionMonth = now.Month
        };

        var latestBalanceYear = await _context.EmployeeLeaveBalances
            .Where(b => b.EmployeeId == employeeId)
            .MaxAsync(b => (int?)b.Year, cancellationToken);

        if (latestBalanceYear.HasValue)
        {
            snapshot.VacationYear = latestBalanceYear.Value;
            snapshot.VacationBalances = await _context.EmployeeLeaveBalances
                .AsNoTracking()
                .Where(b => b.EmployeeId == employeeId && b.Year == latestBalanceYear.Value)
                .OrderBy(b => b.VacationType.SortOrder)
                .ThenBy(b => b.VacationType.NameEn)
                .Select(b => new EmployeeVacationBalanceSummaryDto
                {
                    VacationTypeId = b.VacationTypeId,
                    VacationTypeNameEn = b.VacationType.NameEn,
                    VacationTypeNameAr = b.VacationType.NameAr,
                    AllocatedDays = b.AllocatedDays,
                    CarryOverDays = b.CarryOverDays,
                    ManualAdjustmentDays = b.ManualAdjustmentDays,
                    UsedDays = b.UsedDays,
                    AvailableDays = b.AllocatedDays + b.CarryOverDays + b.ManualAdjustmentDays - b.UsedDays,
                    Notes = b.Notes
                })
                .ToListAsync(cancellationToken);
        }
        else
        {
            snapshot.VacationBalances = Array.Empty<EmployeeVacationBalanceSummaryDto>();
        }

        var permissionLimits = await _context.EmployeePermissionLimits
            .AsNoTracking()
            .Where(l => l.EmployeeId == employeeId)
            .OrderBy(l => l.PermissionType.SortOrder)
            .ThenBy(l => l.PermissionType.NameEn)
            .Select(l => new PermissionLimitProjection(
                l.PermissionTypeId,
                l.PermissionType.NameEn,
                l.PermissionType.NameAr,
                l.MaxHoursPerMonth,
                l.Notes))
            .ToListAsync(cancellationToken);

        var permissionSummaries = new List<EmployeePermissionBalanceSummaryDto>(permissionLimits.Count);

        if (permissionLimits.Count > 0)
        {
            var startOfMonth = new DateTime(snapshot.PermissionYear, snapshot.PermissionMonth, 1);
            var endOfMonth = startOfMonth.AddMonths(1);
            var approvedStatuses = new[] { EmployeeRequestStatus.Approved, EmployeeRequestStatus.Completed };

            var usageLookup = await _context.PermissionRequestDetails
                .AsNoTracking()
                .Where(d => d.EmployeeRequest.EmployeeId == employeeId
                            && d.PermissionDate >= startOfMonth
                            && d.PermissionDate < endOfMonth
                            && approvedStatuses.Contains(d.EmployeeRequest.Status))
                .GroupBy(d => d.PermissionTypeId)
                .Select(g => new
                {
                    PermissionTypeId = g.Key,
                    TotalHours = g.Sum(x => x.TotalHours)
                })
                .ToDictionaryAsync(x => x.PermissionTypeId, x => x.TotalHours, cancellationToken);

            foreach (var limit in permissionLimits)
            {
                usageLookup.TryGetValue(limit.PermissionTypeId, out var usedHours);

                var remaining = limit.MaxHoursPerMonth.HasValue
                    ? Math.Max(0, limit.MaxHoursPerMonth.Value - usedHours)
                    : (decimal?)null;

                permissionSummaries.Add(new EmployeePermissionBalanceSummaryDto
                {
                    PermissionTypeId = limit.PermissionTypeId,
                    PermissionTypeNameEn = limit.PermissionTypeNameEn,
                    PermissionTypeNameAr = limit.PermissionTypeNameAr,
                    MaxHoursPerMonth = limit.MaxHoursPerMonth,
                    UsedHoursThisMonth = usedHours,
                    RemainingHoursThisMonth = remaining,
                    Notes = limit.Notes
                });
            }
        }

        snapshot.PermissionBalances = permissionSummaries;

        return snapshot;
    }

    private sealed record PermissionLimitProjection(
        Guid PermissionTypeId,
        string PermissionTypeNameEn,
        string PermissionTypeNameAr,
        decimal? MaxHoursPerMonth,
        string? Notes);

    private async Task<List<EmployeeDocumentGroupDetailsDto>> GetEmployeeDocumentsAsync(Guid employeeId, CancellationToken cancellationToken)
    {
        var rawDocuments = await _context.EmployeeDocuments
            .AsNoTracking()
            .Where(d => d.EmployeeId == employeeId)
            .OrderByDescending(d => d.CreatedDate)
            .Select(d => new
            {
                d.Id,
                d.DocumentName,
                d.DocumentType,
                d.FilePath,
                d.FileUrl,
                d.Description,
                d.ExpiryDate,
                d.FileSize,
                d.ContentType,
                d.ReviewStatus,
                d.ReviewNote
            })
            .ToListAsync(cancellationToken);

        var processedDocuments = new List<DocumentCacheItem>(rawDocuments.Count);

        foreach (var doc in rawDocuments)
        {
            string? resolvedUrl = doc.FileUrl;

            if (!string.IsNullOrWhiteSpace(doc.FilePath))
            {
                resolvedUrl = await _storageService.DownloadFileUrl(doc.FilePath, cancellationToken);
            }
            else if (!string.IsNullOrWhiteSpace(doc.FileUrl) &&
                     !doc.FileUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                resolvedUrl = await _storageService.DownloadFileUrl(doc.FileUrl, cancellationToken);
            }

            processedDocuments.Add(new DocumentCacheItem(
                doc.Id,
                doc.DocumentType,
                doc.DocumentName,
                doc.Description,
                doc.ExpiryDate,
                resolvedUrl,
                doc.FileSize,
                doc.ContentType,
                doc.ReviewStatus,
                doc.ReviewNote));
        }

        var grouped = processedDocuments
            .GroupBy(d => d.DocumentType)
            .Select(g =>
            {
                var typeInfo = g.Key.GetInfo();
                return new EmployeeDocumentGroupDetailsDto
                {
                    DocumentType = g.Key,
                    DocumentTypeNameEn = typeInfo.NameEn,
                    DocumentTypeNameAr = typeInfo.NameAr,
                    Attachments = g.Select(doc => new EmployeeDocumentAttachmentDetailsDto
                    {
                        Id = doc.Id,
                        DocumentName = doc.DocumentName,
                        Description = doc.Description,
                        ExpiryDate = doc.ExpiryDate,
                        FileUrl = doc.FileUrl,
                        FileSize = doc.FileSize,
                        ContentType = doc.ContentType,
                        ReviewStatus = doc.ReviewStatus,
                        ReviewNote = doc.ReviewNote
                    }).ToList()
                };
            })
            .ToList();

        return grouped;
    }

    private sealed record DocumentCacheItem(
        Guid Id,
        EmployeeDocumentType DocumentType,
        string DocumentName,
        string? Description,
        DateTime? ExpiryDate,
        string? FileUrl,
        long FileSize,
        string ContentType,
        DocumentReviewStatus ReviewStatus,
        string? ReviewNote);

    private async Task<List<EmployeeAssetDetailsDto>> GetEmployeeAssetsAsync(Guid employeeId, CancellationToken cancellationToken)
    {
        var assets = await _context.EmployeeAssets
            .Where(a => a.EmployeeId == employeeId)
            .OrderByDescending(a => a.AssignedDate)
            .ToListAsync(cancellationToken);

        var result = new List<EmployeeAssetDetailsDto>(assets.Count);
        foreach (var a in assets)
        {
            var imageUrl = !string.IsNullOrWhiteSpace(a.ImageUrl)
                ? await _storageService.DownloadFileUrl(a.ImageUrl, cancellationToken)
                : null;

            result.Add(new EmployeeAssetDetailsDto
            {
                Id = a.Id,
                AssetType = a.AssetType,
                AssetName = a.AssetName,
                SerialNumber = a.SerialNumber,
                Model = a.Model,
                Description = a.Description,
                AssignedDate = a.AssignedDate,
                ExpectedReturnDate = a.ExpectedReturnDate,
                ReturnDate = a.ReturnDate,
                IsReturned = a.IsReturned,
                ReturnNotes = a.ReturnNotes,
                Condition = a.Condition,
                Value = a.Value,
                ImageUrl = imageUrl
            });
        }
        return result;
    }
}
