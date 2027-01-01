using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Application.Common.Time;
using HrSystem.Domain.Entities.Attendance;
using HrSystem.Domain.Entities.Employee;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Domain.Entities.Payroll;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Domain.Enums;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using AttendanceEntity = HrSystem.Domain.Entities.Attendance.Attendance;

namespace HrSystem.IntegrationTests.Payroll;

/// <summary>P7: a payroll organization (Egypt branch, Sunday–Thursday, monthly cycle) and the facts payroll reads.</summary>
internal static class PayrollTestData
{
    internal const int Year = 2026;
    internal const int Month = 11;

    internal sealed record PayrollOrg(Guid OrganizationId, Guid BranchId, Guid EmployeeId, TestUser Hr);

    internal static decimal LoanLine(Payslip payslip, Guid loanId) =>
        payslip.PayslipDeductions.Where(d => d.LoanId == loanId).Sum(d => d.Amount);

    internal static Task<T> Query<T>(SharedWorld shared, Func<HrSystem.Infrustructure.Persistence.ApplicationDbContext, Task<T>> query) =>
        AttendanceTestData.QueryAsync(shared, query);

    internal static async Task<PayrollOrg> PayrollOrgAsync(SharedWorld shared, bool deductAbsence = true, string countryCode = "EG",
        bool deductLateness = false)
    {
        var (orgId, hr) = await TenantFixture.AddOrganizationWithUserAsync(shared.Factory, role: RoleNames.HRManager);
        var branchId = await Query(shared, db => db.Branches.IgnoreQueryFilters()
            .Where(b => b.TenantId == orgId).Select(b => b.Id).SingleAsync());
        var employee = (await TenantFixture.AddEmployeesToBranchAsync(shared.Factory, orgId, branchId, 1))[0];

        await Query(shared, async db =>
        {
            var branch = await db.Branches.IgnoreQueryFilters().SingleAsync(b => b.Id == branchId);
            branch.CountryId = await db.Countries.IgnoreQueryFilters().Where(c => c.Code == countryCode).Select(c => c.Id).SingleAsync();

            var emp = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == employee.Id);
            emp.HiringDate = new DateTime(2020, 1, 1);
            emp.StatusId = EmployeeStatusIds.Active;
            emp.TerminationDate = null;

            db.BranchAttendanceSettings.Add(new BranchAttendanceSetting { BranchId = branchId, TenantId = orgId, AllowManual = true });
            db.BranchWorkSchedules.Add(new BranchWorkSchedule
            {
                BranchId = branchId, TenantId = orgId, StartTime = new TimeSpan(9, 0, 0), EndTime = new TimeSpan(17, 0, 0),
                MinimumFullDayHours = 6, MinimumHalfDayHours = 3, AbsentThresholdHours = 3, IsDefault = true, IsActive = true
            });
            db.OrganizationPayrollSettings.Add(new OrganizationPayrollSettings
            {
                TenantId = orgId, CycleType = PayCycleType.MonthlyCalendar, DeductAbsence = deductAbsence,
                DeductLateness = deductLateness
            });
            await db.SaveChangesAsync();
            return 0;
        });

        return new PayrollOrg(orgId, branchId, employee.Id, hr);
    }

    internal static Task AddSalaryAsync(SharedWorld shared, PayrollOrg org, decimal basic, DateTime effective,
        bool isCurrent = true, bool insurance = false) => Query(shared, async db =>
    {
        db.Salaries.Add(new Salary
        {
            EmployeeId = org.EmployeeId, BasicSalary = basic, EffectiveDate = effective, IsCurrent = isCurrent,
            Currency = "EGP", IsSocialInsuranceEnabled = insurance,
            SocialInsuranceEmployeeRate = insurance ? 11 : null, SocialInsuranceEmployerRate = insurance ? 18.75m : null,
            PaymentMethod = "BankTransfer", BankName = "Test Bank", BankAccountNumber = "123",
            TenantId = org.OrganizationId, BranchId = org.BranchId
        });
        await db.SaveChangesAsync();
        return 0;
    });

    internal static Task PunchAsync(SharedWorld shared, PayrollOrg org, IEnumerable<int> days) => Query(shared, async db =>
    {
        foreach (var day in days)
        {
            db.Attendances.Add(new AttendanceEntity
            {
                EmployeeId = org.EmployeeId, Date = new DateTime(Year, Month, day), TenantId = org.OrganizationId,
                BranchId = org.BranchId, CheckInTime = new TimeSpan(9, 0, 0), CheckOutTime = new TimeSpan(17, 0, 0),
                StatusId = AttendanceStatusIds.Present, CheckInMethod = AttendanceMethod.Manual, HalfDayRule = "FULL_DAY"
            });
        }
        await db.SaveChangesAsync();
        return 0;
    });

    /// <summary>An Employee account linked to the payroll employee, for the employee's own salary views.</summary>
    internal static async Task<TestUser> EmployeeUserAsync(SharedWorld shared, PayrollOrg org)
    {
        var user = await UserAsync(shared, org, RoleNames.Employee, org.EmployeeId);
        await UpdateEmployeeAsync(shared, org, e => e.UserId = user.UserId);
        return user;
    }

    /// <summary>A user of the payroll organization (an organization admin has no branch and no employee).</summary>
    internal static async Task<TestUser> UserAsync(SharedWorld shared, PayrollOrg org, string role, Guid? employeeId = null)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<HrSystem.Domain.Entities.Account.ApplicationUser>>();
        var username = $"payroll.{role.ToLowerInvariant()}.{Guid.NewGuid():N}@test.local";
        Guid? branchId = role == RoleNames.OrganizationAdmin ? null : org.BranchId;
        var user = new HrSystem.Domain.Entities.Account.ApplicationUser
        {
            Id = Guid.NewGuid(), UserName = username, Email = username, EmailConfirmed = true, FullName = username,
            IsActive = true, OrganizationId = org.OrganizationId, EmployeeId = employeeId, BranchId = branchId
        };
        (await users.CreateAsync(user, TenantFixture.Password)).Succeeded.Should().BeTrue();
        await users.AddToRoleAsync(user, role);
        return new TestUser(role, username, TenantFixture.Password, user.Id, employeeId, org.OrganizationId, branchId);
    }

    internal static Task UpdateEmployeeAsync(SharedWorld shared, PayrollOrg org, Action<Employee> change) => Query(shared, async db =>
    {
        change(await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == org.EmployeeId));
        await db.SaveChangesAsync();
        return 0;
    });

    internal static Task AddStatusAsync(SharedWorld shared, PayrollOrg org, params (Guid Status, DateTime From, DateTime? To)[] periods) =>
        Query(shared, async db =>
        {
            foreach (var (status, from, to) in periods)
            {
                db.EmployeeStatusHistories.Add(new EmployeeStatusHistory
                {
                    EmployeeId = org.EmployeeId, StatusId = status, EffectiveFrom = from, EffectiveTo = to,
                    TenantId = org.OrganizationId
                });
            }
            var employee = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == org.EmployeeId);
            employee.StatusId = periods[^1].Status;
            await db.SaveChangesAsync();
            return 0;
        });

    internal static Task<Guid> AddLoanAsync(SharedWorld shared, PayrollOrg org, decimal remaining, decimal monthly,
        DateTime? start = null, DateTime? end = null) => Query(shared, async db =>
    {
        var loan = new Loan
        {
            EmployeeId = org.EmployeeId, LoanName = "Car", TotalAmount = remaining, RemainingAmount = remaining,
            MonthlyDeduction = monthly, InstallmentMonths = (int)Math.Ceiling(remaining / monthly),
            StartDate = start ?? new DateTime(2026, 10, 1), EndDate = end, TenantId = org.OrganizationId, BranchId = org.BranchId
        };
        db.Loans.Add(loan);
        await db.SaveChangesAsync();
        return loan.Id;
    });

    internal static Task AddVacationAsync(SharedWorld shared, PayrollOrg org, int from, int to, bool isPaid) => Query(shared, async db =>
    {
        var type = await RequestTypeAsync(db, "Vacation");
        var vacationType = new VacationType
        {
            NameEn = isPaid ? "Annual" : "Unpaid", NameAr = isPaid ? "سنوية" : "بدون أجر", IsPaid = isPaid,
            TenantId = org.OrganizationId
        };
        db.VacationTypes.Add(vacationType);
        var request = new EmployeeRequest
        {
            EmployeeId = org.EmployeeId, RequestTypeId = type.Id, Status = EmployeeRequestStatus.Approved, Title = "Vacation",
            StartDate = new DateTime(Year, Month, from), EndDate = new DateTime(Year, Month, to),
            TenantId = org.OrganizationId, BranchId = org.BranchId
        };
        db.EmployeeRequests.Add(request);
        db.VacationRequestDetails.Add(new VacationRequestDetail
        {
            EmployeeRequestId = request.Id, VacationTypeId = vacationType.Id, TotalDays = to - from + 1, IsPaid = isPaid
        });
        await db.SaveChangesAsync();
        return 0;
    });

    internal static Task AddOvertimeAsync(SharedWorld shared, PayrollOrg org, DateTime date, TimeSpan hours, decimal multiplier) =>
        Query(shared, async db =>
        {
            var type = await RequestTypeAsync(db, "OverTime");
            var overtimeType = new OvertimeType
            {
                NameEn = "Holiday", NameAr = "عطلة", DefaultMultiplier = multiplier, TenantId = org.OrganizationId
            };
            db.OvertimeTypes.Add(overtimeType);
            var request = new EmployeeRequest
            {
                EmployeeId = org.EmployeeId, RequestTypeId = type.Id, Status = EmployeeRequestStatus.Approved, Title = "Overtime",
                StartDate = date.Date, EndDate = date.Date, TenantId = org.OrganizationId, BranchId = org.BranchId
            };
            db.EmployeeRequests.Add(request);
            db.OvertimeRequestDetails.Add(new OvertimeRequestDetail
            {
                EmployeeRequestId = request.Id, OvertimeTypeId = overtimeType.Id, OvertimeDate = date,
                PlannedHours = hours, ActualHours = hours, Multiplier = multiplier
            });
            await db.SaveChangesAsync();
            return 0;
        });

    internal static async Task<RequestType> RequestTypeAsync(HrSystem.Infrustructure.Persistence.ApplicationDbContext db, string code)
    {
        var type = await db.RequestTypes.IgnoreQueryFilters().FirstOrDefaultAsync(t => t.Code == code && !t.IsDeleted);
        if (type is not null) return type;
        type = new RequestType { Id = Guid.NewGuid(), Code = code, NameEn = code, NameAr = code };
        db.RequestTypes.Add(type);
        return type;
    }

    internal static async Task<JsonElement> GenerateRawAsync(SharedWorld shared, PayrollOrg org, int month = Month,
        bool updateExisting = false, DateTimeOffset? clock = null)
    {
        HttpClient hr;
        WebApplicationFactoryHolder? holder = null;
        if (clock.HasValue)
        {
            holder = new WebApplicationFactoryHolder(shared.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IClock>();
                services.AddSingleton<IClock>(new FixedClock(clock.Value));
            })));
            hr = holder.Factory.CreateClient();
            hr.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await shared.Api.TokenAsync(org.Hr));
        }
        else
        {
            hr = await shared.Api.AsAsync(org.Hr);
        }

        try
        {
            var response = await hr.PostAsJsonAsync("api/Payroll/generate-payslips",
                new { month, year = Year, employeeId = org.EmployeeId, updateExisting });
            var body = await response.Content.ReadAsStringAsync();
            response.StatusCode.Should().Be(HttpStatusCode.OK, body);
            return JsonDocument.Parse(body).RootElement.GetProperty("data").Clone();
        }
        finally
        {
            if (holder is not null) await holder.Factory.DisposeAsync();
        }
    }

    internal static async Task<Payslip> GenerateAsync(SharedWorld shared, PayrollOrg org, int month = Month,
        bool updateExisting = false, DateTimeOffset? clock = null)
    {
        var result = await GenerateRawAsync(shared, org, month, updateExisting, clock);
        result.GetProperty("payslipsGenerated").GetInt32().Should().Be(1, result.ToString());
        return await Query(shared, db => db.Payslips.IgnoreQueryFilters()
            .Include(p => p.PayslipDeductions)
            .SingleAsync(p => p.EmployeeId == org.EmployeeId && p.PayrollCycle.Month == month && !p.IsDeleted));
    }

    private sealed record WebApplicationFactoryHolder(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory);

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow => now;
    }
}
