using ErrorOr;
using HrSystem.Application.Common.Security;
using HrSystem.Application.Features.Employees.Common;
using HrSystem.Application.Features.Employees.Queries.GetEmployeeById;
using HrSystem.Application.Features.LeaveBalances;
using HrSystem.Application.Features.Payroll.Commands.ConfigureEmployeePayroll;
using HrSystem.Domain.Entities.Account;
using HrSystem.Domain.Entities.Attendance;
using HrSystem.Domain.Entities.Employee;
using HrSystem.Domain.Entities.Leave;
using HrSystem.Domain.Entities.Lifecycle;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.Extensions;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Storage.AWS3.Services;
using System.IO;
using HrSystem.Shared.CurrentUser;

namespace HrSystem.Application.Features.Employees.Commands.CreateEmployee;

public class CreateEmployeeFullCommandHandler : IRequestHandler<CreateEmployeeFullCommand, ErrorOr<GenericResponse<EmployeeDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly IStorageService _storageService;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly RoleManager<ApplicationRole> _roleManager;
    private readonly IEmployeeStatusService _statusService;
    private readonly HrSystem.Application.Features.Organizations.Common.IOrganizationEntitlements _entitlements;

    public CreateEmployeeFullCommandHandler(
        ApplicationDbContext context,
        IStorageService storageService,
        UserManager<ApplicationUser> userManager,
        RoleManager<ApplicationRole> roleManager,
        IEmployeeStatusService statusService,
        HrSystem.Application.Features.Organizations.Common.IOrganizationEntitlements entitlements)
    {
        _context = context;
        _storageService = storageService;
        _userManager = userManager;
        _roleManager = roleManager;
        _statusService = statusService;
        _entitlements = entitlements;
    }

    public async Task<ErrorOr<GenericResponse<EmployeeDto>>> Handle(
        CreateEmployeeFullCommand request,
        CancellationToken cancellationToken)
    {
        // SEC-09 / SEC-22: check the role before anything is written, so a refusal is a clean 403.
        if (request.JobInfo.RoleId.HasValue && request.JobInfo.RoleId.Value != Guid.Empty)
        {
            var requestedRole = await _roleManager.FindByIdAsync(request.JobInfo.RoleId.Value.ToString());
            if (requestedRole is null)
            {
                return Error.NotFound("Role.NotFound", "The specified role was not found");
            }

            var assignment = RoleAssignmentPolicy.EnsureCanAssign([requestedRole.Name!], null, []);
            if (assignment.IsError)
            {
                return assignment.Errors;
            }
        }

        // MT-06: branch, department, job title and manager must belong to the caller's organization;
        // the tenant filter hides other organizations' rows.
        var job = request.JobInfo;
        if (job.BranchId.HasValue && !await _context.Branches.AnyAsync(b => b.Id == job.BranchId.Value, cancellationToken))
            return Error.NotFound("Branch.NotFound", "Branch not found");
        if (!await _context.Departments.AnyAsync(d => d.Id == job.DepartmentId, cancellationToken))
            return Error.NotFound("Department.NotFound", "Department not found");
        if (!await _context.JobTitles.AnyAsync(j => j.Id == job.JobTitleId, cancellationToken))
            return Error.NotFound("JobTitle.NotFound", "Job title not found");
        if (job.DirectManagerId.HasValue && !await _context.Employees.AnyAsync(e => e.Id == job.DirectManagerId.Value, cancellationToken))
            return Error.NotFound("Employee.ManagerNotFound", "Direct manager not found");

        // ORG-04: MaxEmployees of the plan (employees who left do not hold a seat).
        if (CurrentUser.WriteOrganizationId is { } seatOrganizationId)
        {
            var seat = await _entitlements.EnsureEmployeeSeatAsync(seatOrganizationId, cancellationToken);
            if (seat.IsError)
                return seat.Errors;
        }

        // EMP-13: Identity e-mails and user names are global (every organization), so check them here and
        // answer 409 before anything is written.
        if (request.JobInfo.RoleId.HasValue && request.JobInfo.RoleId.Value != Guid.Empty)
        {
            var normalized = _userManager.NormalizeEmail(request.PersonalInfo.Email);
            var normalizedName = _userManager.NormalizeName(request.PersonalInfo.Email);
            if (await _context.Users.AnyAsync(u => u.NormalizedEmail == normalized || u.NormalizedUserName == normalizedName, cancellationToken))
            {
                return Error.Conflict("User.EmailExists", $"A user account with email '{request.PersonalInfo.Email}' already exists");
            }
        }

        Employee employee = null!;
        string? temporaryPassword = null;
        var strategy = _context.Database.CreateExecutionStrategy();
        try
        {
            await strategy.ExecuteAsync(async () =>
            {
                // DATA-17: a retried attempt starts clean: nothing tracked from the rolled-back attempt and no
                // files left in storage from it.
                _context.ChangeTracker.Clear();
                await DeleteUploadedFilesAsync();
                await CreateInTransactionAsync();
            });
        }
        catch
        {
            await DeleteUploadedFilesAsync();
            throw;
        }

        async Task CreateInTransactionAsync()
        {
            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
            temporaryPassword = null;

            employee = await CreateEmployeeAsync(request.PersonalInfo, request.JobInfo, cancellationToken);

            await ConfigureAttendanceProfileAsync(employee, request.Attendance, request.JobInfo.HiringDate, cancellationToken);

            var assetsResult = await AssignEmployeeAssetsAsync(employee, request.Assets, cancellationToken);
            if (assetsResult.IsError)
            {
                await transaction.RollbackAsync(cancellationToken);
                throw new BusinessRuleException(string.Join("; ", assetsResult.Errors.Select(e => e.Description)));
            }

            var documentsResult = await UploadEmployeeDocumentsAsync(employee, request.Documents, cancellationToken);
            if (documentsResult.IsError)
            {
                await transaction.RollbackAsync(cancellationToken);
                throw new BusinessRuleException(string.Join("; ", documentsResult.Errors.Select(e => e.Description)));
            }

            var payrollResult = await ConfigureEmployeePayrollAsync(employee, request.Payroll, cancellationToken);
            if (payrollResult.IsError)
            {
                await transaction.RollbackAsync(cancellationToken);
                throw new BusinessRuleException(string.Join("; ", payrollResult.Errors.Select(e => e.Description)));
            }

            // Create leave balances using form data or defaults
            await CreateLeaveBalancesAsync(employee, request.Leaves, cancellationToken);

            // Create user account and assign role if RoleId provided
            if (request.JobInfo.RoleId.HasValue && request.JobInfo.RoleId.Value != Guid.Empty)
            {
                var userResult = await CreateUserAccountAsync(employee, request.PersonalInfo, request.JobInfo, cancellationToken);
                if (userResult.IsError)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    throw new BusinessRuleException(string.Join("; ", userResult.Errors.Select(e => e.Description)));
                }

                temporaryPassword = userResult.Value;
            }

            await transaction.CommitAsync(cancellationToken);
        }

        var dto = await EmployeeCommandHelper.BuildEmployeeDtoAsync(_context, employee.Id, cancellationToken);

        return new GenericResponse<EmployeeDto>
        {
            Success = true,
            Message = "Employee created with payroll configuration",
            Data = dto with { TemporaryPassword = temporaryPassword }
        };
    }

    /// <summary>Keys uploaded by the current attempt; removed again if the attempt does not commit (DATA-17).</summary>
    private readonly List<string> _uploadedKeys = new();

    private async Task DeleteUploadedFilesAsync()
    {
        foreach (var key in _uploadedKeys)
        {
            try
            {
                await _storageService.Delete(key, CancellationToken.None);
            }
            catch
            {
                // best effort: a storage outage must not hide the original failure
            }
        }
        _uploadedKeys.Clear();
    }

    private async Task<Employee> CreateEmployeeAsync(
        CreateEmployeePersonalInfoSection personal,
        CreateEmployeeJobInfoSection job,
        CancellationToken cancellationToken)
    {
        var tenantId = CurrentUser.WriteOrganizationId
            ?? throw new TenantRequiredException(nameof(Employee));
        var employeeCode = await EmployeeCommandHelper.GenerateEmployeeCodeAsync(_context, tenantId, cancellationToken);

        var employee = new Employee
        {
            EmployeeCode = employeeCode,
            FirstNameAr = personal.FirstNameAr,
            LastNameAr = personal.LastNameAr,
            FirstNameEn = personal.FirstNameEn,
            LastNameEn = personal.LastNameEn,
            NationalId = personal.NationalId,
            PassportNumber = personal.PassportNumber,
            DateOfBirth = personal.DateOfBirth,
            GenderId = personal.GenderId,
            MaritalStatusId = personal.MaritalStatusId,
            Email = personal.Email,
            PhoneNumber = personal.PhoneNumber,
            MobileNumber = personal.MobileNumber,
            AddressAr = personal.AddressAr,
            AddressEn = personal.AddressEn,
            City = personal.City,
            Country = personal.Country,
            StatusId = EmployeeStatusIds.Probation,
            TenantId = Guid.Empty
        };

        _context.Employees.Add(employee);
        await _context.SaveChangesAsync(cancellationToken);

        employee.DepartmentId = job.DepartmentId;
        employee.JobTitleId = job.JobTitleId;
        employee.DirectManagerId = job.DirectManagerId;
        employee.BranchId = job.BranchId;
        employee.ContractTypeId = job.ContractTypeId;
        employee.HiringDate = job.HiringDate;
        employee.ProbationPeriodMonths = job.ProbationPeriodMonths;
        employee.ProbationEndDate = job.HiringDate.AddMonths(job.ProbationPeriodMonths);
        // EMP-05: a new hire stays on Probation until ProbationEndDate (the P12 job moves them to Active).
        employee.StatusId = job.ProbationPeriodMonths > 0 && employee.ProbationEndDate > DateTime.UtcNow.Date
            ? EmployeeStatusIds.Probation
            : EmployeeStatusIds.Active;
        _statusService.OpenInitialPeriod(employee); // D-05: first status period, from the hiring date

        await _context.SaveChangesAsync(cancellationToken);

        return employee;
    }

    private async Task ConfigureAttendanceProfileAsync(
        Employee employee,
        CreateEmployeeAttendanceSection? attendanceSection,
        DateTime hiringDate,
        CancellationToken cancellationToken)
    {
        if (attendanceSection is null)
        {
            return;
        }

        var attendanceProfile = new HrSystem.Domain.Entities.Attendance.Attendance
        {
            EmployeeId = employee.Id,
            Date = hiringDate.Date,
            StatusId = AttendanceStatusIds.Present,
            IsConfigurationRecord = true,
            WorkShift = attendanceSection.WorkShift,
            WorkDays = attendanceSection.WorkDays,
            GracePeriod = attendanceSection.GracePeriod,
            MaxLatePerMonth = attendanceSection.MaxLatePerMonth,
            OvertimeEligible = attendanceSection.OvertimeEligible,
            AttendanceMethod = attendanceSection.AttendanceMethod,
            LateDeductionPolicy = attendanceSection.LateDeductionPolicy,
            AbsenceDeductionPolicy = attendanceSection.AbsenceDeductionPolicy,
            HalfDayRule = attendanceSection.HalfDayRule,
            MissingCheckoutHandling = attendanceSection.MissingCheckoutHandling
        };

        _context.Attendances.Add(attendanceProfile);
        await _context.SaveChangesAsync(cancellationToken);
    }

    private async Task<ErrorOr<Unit>> UploadEmployeeDocumentsAsync(
        Employee employee,
        CreateEmployeeDocumentsSection? documentsSection,
        CancellationToken cancellationToken)
    {
        if (documentsSection is not { Types.Count: > 0 })
        {
            return Unit.Value;
        }

        var documentEntities = new List<EmployeeDocument>();

        foreach (var group in documentsSection.Types)
        {
            if (group.Attachments == null || group.Attachments.Count == 0)
            {
                continue;
            }

            var typeInfo = group.DocumentType.GetInfo();

            foreach (var attachment in group.Attachments)
            {
                if (attachment == null || attachment.Length == 0)
                {
                    continue;
                }

                var stored = await _storageService.Upload(attachment, cancellationToken);
                if (stored == null || string.IsNullOrWhiteSpace(stored.Key))
                {
                    return Error.Failure("EmployeeDocuments.UploadFailed", "Failed to upload employee documents to storage");
                }
                _uploadedKeys.Add(stored.Key);

                var fileUrl = await _storageService.DownloadFileUrl(stored.Key, cancellationToken);
                var documentName = string.IsNullOrWhiteSpace(attachment.FileName)
                    ? typeInfo.NameEn
                    : Path.GetFileName(attachment.FileName);

                documentEntities.Add(new EmployeeDocument
                {
                    EmployeeId = employee.Id,
                    DocumentType = group.DocumentType,
                    DocumentName = documentName,
                    FilePath = stored.Key,
                    FileUrl = fileUrl,
                    Description = null,
                    ExpiryDate = null,
                    FileSize = attachment.Length,
                    ContentType = string.IsNullOrWhiteSpace(attachment.ContentType)
                        ? "application/octet-stream"
                        : attachment.ContentType,
                    TenantId = employee.TenantId,
                    BranchId = employee.BranchId
                });
            }
        }

        if (documentEntities.Count == 0)
        {
            return Unit.Value;
        }

        _context.EmployeeDocuments.AddRange(documentEntities);
        await _context.SaveChangesAsync(cancellationToken);

        return Unit.Value;
    }

    private async Task<ErrorOr<Unit>> ConfigureEmployeePayrollAsync(
        Employee employee,
        CreateEmployeePayrollSection payroll,
        CancellationToken cancellationToken)
    {
        // Configure salary directly instead of dispatching via MediatR
        // to avoid the payroll handler re-querying the employee (which can fail
        // within the same transaction when CreateEmployee just inserted it).
        // MT-06: the employee's organization (SaveChanges already refused a row without one).
        var tenantId = employee.TenantId;

        var branchId = employee.BranchId;

        var currency = !string.IsNullOrWhiteSpace(payroll.Currency)
            ? payroll.Currency.Trim().ToUpperInvariant()
            : "EGP";

        var salary = new Domain.Entities.Payroll.Salary
        {
            EmployeeId = employee.Id,
            BasicSalary = payroll.BasicSalary,
            EffectiveDate = payroll.EffectiveDate,
            Notes = payroll.Notes,
            IsCurrent = true,
            Currency = currency,
            IsSocialInsuranceEnabled = payroll.IncludeSocialInsurance,
            SocialInsuranceEmployeeRate = payroll.SocialInsuranceEmployeeRate,
            SocialInsuranceEmployerRate = payroll.SocialInsuranceEmployerRate,
            PaymentMethod = payroll.PaymentMethod,
            BankName = payroll.BankInfo?.BankName,
            BankBranch = payroll.BankInfo?.BankBranch,
            BankAccountNumber = payroll.BankInfo?.AccountNumber,
            BankIban = payroll.BankInfo?.Iban,
            BankSwiftCode = payroll.BankInfo?.SwiftCode,
            TenantId = tenantId,
            BranchId = branchId
        };

        _context.Salaries.Add(salary);

        if (payroll.Allowances is { Count: > 0 })
        {
            foreach (var a in payroll.Allowances)
            {
                salary.Allowances.Add(new Domain.Entities.Payroll.SalaryAllowance
                {
                    SalaryId = salary.Id,
                    NameAr = a.NameAr,
                    NameEn = a.NameEn,
                    Description = a.Description,
                    IsTaxable = a.IsTaxable,
                    IsSubjectToInsurance = a.IsSubjectToInsurance,
                    IncludeInEndOfService = a.IncludeInEndOfService,
                    Amount = a.Amount ?? 0m,
                    IsPercentage = a.IsPercentage,
                    PercentageValue = a.PercentageValue
                });
            }
        }

        if (payroll.Deductions is { Count: > 0 })
        {
            foreach (var d in payroll.Deductions)
            {
                salary.Deductions.Add(new Domain.Entities.Payroll.SalaryDeduction
                {
                    SalaryId = salary.Id,
                    NameAr = d.NameAr,
                    NameEn = d.NameEn,
                    Description = d.Description,
                    IsRecurring = d.IsRecurring,
                    Amount = d.Amount ?? 0m,
                    IsPercentage = d.IsPercentage,
                    PercentageValue = d.PercentageValue
                });
            }
        }

        await _context.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }

    private async Task<ErrorOr<Unit>> AssignEmployeeAssetsAsync(
        Employee employee,
        CreateEmployeeAssetsSection? assetsSection,
        CancellationToken cancellationToken)
    {
        if (assetsSection is not { Assets.Count: > 0 })
        {
            return Unit.Value;
        }

        var assetEntities = new List<EmployeeAsset>();

        foreach (var asset in assetsSection.Assets)
        {
            if (asset == null)
            {
                continue;
            }

            string? imageKey = null;
            if (asset.Image != null && asset.Image.Length > 0)
            {
                var stored = await _storageService.Upload(asset.Image, cancellationToken);
                if (stored != null && !string.IsNullOrWhiteSpace(stored.Key))
                {
                    _uploadedKeys.Add(stored.Key);
                    imageKey = stored.Key;
                }
            }

            assetEntities.Add(new EmployeeAsset
            {
                EmployeeId = employee.Id,
                AssetType = asset.AssetType,
                AssetName = asset.AssetName,
                SerialNumber = asset.SerialNumber,
                Model = asset.Model,
                Description = asset.Description,
                AssignedDate = asset.AssignedDate,
                ExpectedReturnDate = asset.ExpectedReturnDate,
                ReturnDate = asset.ReturnDate,
                IsReturned = asset.IsReturned,
                ReturnNotes = asset.ReturnNotes,
                Condition = asset.Condition,
                Value = asset.Value,
                ImageUrl = imageKey,
                TenantId = employee.TenantId
            });
        }

        if (assetEntities.Count == 0)
        {
            return Unit.Value;
        }

        _context.EmployeeAssets.AddRange(assetEntities);
        await _context.SaveChangesAsync(cancellationToken);

        return Unit.Value;
    }

    private async Task CreateLeaveBalancesAsync(Employee employee, CreateEmployeeLeavesSection? leaves, CancellationToken cancellationToken)
    {
        var currentYear = DateTime.UtcNow.Year;

        var vacationTypes = await _context.VacationTypes
            .AsNoTracking()
            .Where(v => v.IsActive && v.IsPaid)
            .Select(v => new { v.Id, v.NameEn, v.MaxDaysPerYear })
            .ToListAsync(cancellationToken);

        if (vacationTypes.Count == 0) return;

        // EMP-07: the default is each type's own MaxDaysPerYear (the organization's setting), not a hardcoded
        // 21/14/7 keyed by English name. The wizard's named fields still override their type when sent.
        var overrides = new Dictionary<string, decimal?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Annual Leave"] = leaves?.Annual,
            ["Sick Leave"] = leaves?.Sick,
            ["Emergency Leave"] = leaves?.Emergency,
            ["Compensatory Leave"] = leaves?.Compensatory
        };

        // REQ-21: the policy default is prorated by the hiring date. A paid type with no MaxDaysPerYear and no
        // value sent gets no row, so it stays not balance-tracked (LeaveEntitlement) instead of a 0-day balance.
        foreach (var vt in vacationTypes)
        {
            decimal allocatedDays;
            if (overrides.TryGetValue(vt.NameEn, out var sent) && sent.HasValue)
                allocatedDays = sent.Value;
            else if (vt.MaxDaysPerYear is { } maxDays)
                allocatedDays = LeaveEntitlement.Allocation(maxDays, employee.HiringDate, currentYear);
            else
                continue;

            _context.EmployeeLeaveBalances.Add(new EmployeeLeaveBalance
            {
                EmployeeId = employee.Id,
                VacationTypeId = vt.Id,
                Year = currentYear,
                AllocatedDays = allocatedDays,
                CarryOverDays = 0m,
                ManualAdjustmentDays = 0m,
                UsedDays = 0m,
                TenantId = employee.TenantId,
                BranchId = employee.BranchId,
                Notes = "Initial allocation"
            });
        }

        await _context.SaveChangesAsync(cancellationToken);
    }

    /// <returns>The account's temporary password (D-10).</returns>
    private async Task<ErrorOr<string>> CreateUserAccountAsync(
        Employee employee,
        CreateEmployeePersonalInfoSection personal,
        CreateEmployeeJobInfoSection job,
        CancellationToken cancellationToken)
    {
        var role = await _roleManager.FindByIdAsync(job.RoleId!.Value.ToString());
        if (role == null)
        {
            return Error.NotFound("Role.NotFound", "The specified role was not found");
        }

        // Check if email already used by another user
        var existingUser = await _userManager.FindByEmailAsync(personal.Email);
        if (existingUser != null)
        {
            return Error.Conflict("User.EmailExists", $"A user account with email '{personal.Email}' already exists");
        }

        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = personal.Email,
            Email = personal.Email,
            EmailConfirmed = true,
            FullName = $"{personal.FirstNameEn} {personal.LastNameEn}".Trim(),
            IsActive = true,
            OrganizationId = employee.TenantId,
            BranchId = employee.BranchId,
            EmployeeId = employee.Id,
            CreatedDate = DateTimeOffset.UtcNow,
            MustChangePassword = true
        };

        // D-10 / SEC-21: a random temporary password, returned once; never one derived from the National ID.
        var temporaryPassword = Utils.GeneratePassword();
        var createResult = await _userManager.CreateAsync(user, temporaryPassword);
        if (!createResult.Succeeded)
        {
            var errors = string.Join("; ", createResult.Errors.Select(e => e.Description));
            return Error.Validation("User.CreateFailed", errors);
        }

        // Add to ASP.NET Identity role
        var roleResult = await _userManager.AddToRoleAsync(user, role.Name!);
        if (!roleResult.Succeeded)
        {
            return Error.Validation("User.RoleAssignFailed", string.Join("; ", roleResult.Errors.Select(e => e.Description)));
        }

        // Add UserBranchRole record
        var branchId = employee.BranchId ?? job.BranchId;
        if (branchId.HasValue)
        {
            _context.UserBranchRoles.Add(new UserBranchRole
            {
                UserId = user.Id,
                BranchId = branchId.Value,
                RoleName = role.Name!
            });
        }

        // Link employee to user
        employee.UserId = user.Id;
        await _context.SaveChangesAsync(cancellationToken);

        return temporaryPassword;
    }
}
