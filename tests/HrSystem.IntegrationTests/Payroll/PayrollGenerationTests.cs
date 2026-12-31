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

/// <summary>
/// P7 chunk A: generation through the API on the real database. November 2026 has 22 Sunday–Thursday working
/// days (1–5, 8–12, 15–19, 22–26, 29–30) and 30 calendar days, so a basic of 22,000 is 1,000 a working day and
/// 733.33 a calendar day.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class PayrollGenerationTests
{
    private const int Year = 2026;
    private const int Month = 11;
    private readonly SqlServerFixture _sql;

    public PayrollGenerationTests(SqlServerFixture sql) => _sql = sql;

    private static readonly int[] WorkingDays = { 1, 2, 3, 4, 5, 8, 9, 10, 11, 12, 15, 16, 17, 18, 19, 22, 23, 24, 25, 26, 29, 30 };

    [Fact]
    public async Task Approved_Paid_Leave_Not_Deducted_Unpaid_Leave_Deducted()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        await PunchAsync(shared, org, WorkingDays.Except(new[] { 15, 16, 17, 22, 23 }));
        await AddVacationAsync(shared, org, 15, 17, isPaid: true);
        await AddVacationAsync(shared, org, 22, 23, isPaid: false);

        var payslip = await GenerateAsync(shared, org);

        payslip.AbsentDays.Should().Be(0, "an approved paid vacation is not an absence (PAY-03)");
        payslip.UnpaidLeaveDays.Should().Be(2);
        payslip.LeaveDeductions.Should().Be(2_000);
        payslip.BasicSalary.Should().Be(22_000);
        payslip.PayslipDeductions.Select(d => d.DeductionNameEn).Should().Equal("Unpaid Leave Deduction");
        // Taxed on 20,000: (240,000 − 20,000) → 34,250 a year → 2,854.17 a month.
        payslip.IncomeTax.Should().Be(2_854.17m);
        payslip.NetSalary.Should().Be(20_000 - 2_854.17m);
    }

    [Fact]
    public async Task Generate_MidPeriod_Does_Not_Deduct_Future_Days()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        // Worked every day up to the 17th except the 4th; today is the 18th in Cairo.
        await PunchAsync(shared, org, WorkingDays.Where(d => d <= 17 && d != 4));

        var payslip = await GenerateAsync(shared, org, clock: new DateTimeOffset(2026, 11, 18, 10, 0, 0, TimeSpan.Zero));

        payslip.AbsentDays.Should().Be(1, "the 4th only; the 18th to the 30th have not happened yet (PAY-02)");
        payslip.TotalWorkingDays.Should().Be(22, "the daily rate still divides by the whole period");
        payslip.PayslipDeductions.Single(d => d.DeductionNameEn == "Absence Deduction").Amount.Should().Be(1_000);
    }

    [Fact]
    public async Task Future_Salary_Not_Applied_Before_EffectiveDate()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1), isCurrent: false);
        await AddSalaryAsync(shared, org, 33_000, new DateTime(2026, 12, 1));

        (await GenerateAsync(shared, org)).BasicSalary.Should().Be(22_000, "the raise starts in December (PAY-07)");
    }

    [Fact]
    public async Task Salary_Change_MidMonth_Prorated()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1), isCurrent: false);
        await AddSalaryAsync(shared, org, 33_000, new DateTime(2026, 11, 16));

        // 15 days × 22,000 / 30 + 15 days × 33,000 / 30 = 11,000 + 16,500.
        (await GenerateAsync(shared, org)).BasicSalary.Should().Be(27_500);
    }

    [Fact]
    public async Task Terminated_Status_Without_Date_Gets_No_Payslip()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        await UpdateEmployeeAsync(shared, org, e => { e.StatusId = EmployeeStatusIds.Terminated; e.TerminationDate = null; });

        var result = await GenerateRawAsync(shared, org);

        result.GetProperty("payslipsGenerated").GetInt32().Should().Be(0);
        result.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).Should()
            .Contain(w => w!.Contains("PAY-15"));
    }

    [Fact]
    public async Task Suspended_Full_Month_No_Payslip_And_Loan_Deferred()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        await AddStatusAsync(shared, org, (EmployeeStatusIds.Active, new DateTime(2020, 1, 1), new DateTime(2026, 10, 15)),
            (EmployeeStatusIds.Suspended, new DateTime(2026, 10, 15), null));
        var loanId = await AddLoanAsync(shared, org, 1_000, 500);

        var result = await GenerateRawAsync(shared, org);

        result.GetProperty("payslipsGenerated").GetInt32().Should().Be(0, "D-05: a full suspension is not paid");
        (await Query(shared, db => db.PayslipDeductions.IgnoreQueryFilters().AnyAsync(d => d.LoanId == loanId)))
            .Should().BeFalse("the installment waits for the next paid month");
    }

    [Fact]
    public async Task Suspended_From_21st_Paid_20_Of_30_And_Shows_Suspension_Days()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        await AddStatusAsync(shared, org, (EmployeeStatusIds.Active, new DateTime(2020, 1, 1), new DateTime(2026, 11, 21)),
            (EmployeeStatusIds.Suspended, new DateTime(2026, 11, 21), null));
        await PunchAsync(shared, org, WorkingDays.Where(d => d <= 20));

        var payslip = await GenerateAsync(shared, org);

        payslip.BasicSalary.Should().Be(14_666.67m); // 22,000 × 20 / 30
        payslip.SuspendedDays.Should().Be(10);
        payslip.AbsentDays.Should().Be(0, "suspended days are not absences");
    }

    [Fact]
    public async Task Reactivated_MidMonth_Paid_From_Reactivation()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        await AddStatusAsync(shared, org, (EmployeeStatusIds.Suspended, new DateTime(2026, 10, 1), new DateTime(2026, 11, 16)),
            (EmployeeStatusIds.Active, new DateTime(2026, 11, 16), null));

        var payslip = await GenerateAsync(shared, org);

        payslip.BasicSalary.Should().Be(11_000); // 15 of 30 days
        payslip.SuspendedDays.Should().Be(15);
    }

    [Fact]
    public async Task Egypt_Tax_And_Insurance_From_Branch_Country()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 10_000, new DateTime(2020, 1, 1), insurance: true);

        var payslip = await GenerateAsync(shared, org);

        // 10,000 × 11 % = 1,100; (8,900 × 12 − 20,000) = 86,800 → 7,110 a year → 592.50 a month.
        payslip.SocialInsuranceEmployee.Should().Be(1_100);
        payslip.SocialInsuranceEmployer.Should().Be(1_875);
        payslip.IncomeTax.Should().Be(592.5m);
        payslip.NetSalary.Should().Be(8_307.5m);
    }

    [Fact]
    public async Task Insurance_Clamped_To_Max_Insurable_Wage()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 50_000, new DateTime(2020, 1, 1), insurance: true);

        (await GenerateAsync(shared, org)).SocialInsuranceEmployee.Should().Be(1_837, "16,700 × 11 % (PAY-18)");
    }

    [Fact]
    public async Task No_Income_Tax_For_A_Country_Without_A_Table()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false, countryCode: "SA");
        await AddSalaryAsync(shared, org, 30_000, new DateTime(2020, 1, 1));

        (await GenerateAsync(shared, org)).IncomeTax.Should().Be(0);
    }

    [Fact]
    public async Task Loan_Final_Installment_Not_Double_Deducted_Across_Unpaid()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        var loanId = await AddLoanAsync(shared, org, 1_000, 600, start: new DateTime(2026, 10, 1));

        var october = await GenerateAsync(shared, org, month: 10);
        var november = await GenerateAsync(shared, org);

        LoanLine(october, loanId).Should().Be(600);
        LoanLine(november, loanId).Should().Be(400, "October's unpaid 600 is already counted (DATA-09)");
    }

    [Fact]
    public async Task Regenerate_Keeps_The_Same_Loan_Installment()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        var loanId = await AddLoanAsync(shared, org, 1_000, 600, start: new DateTime(2026, 11, 1));

        LoanLine(await GenerateAsync(shared, org), loanId).Should().Be(600);
        LoanLine(await GenerateAsync(shared, org, updateExisting: true), loanId).Should().Be(600,
            "the payslip being regenerated does not count as another pending deduction");
    }

    [Fact]
    public async Task Loan_Collected_After_Its_End_Date_While_Balance_Left()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        // 3 × 200 was scheduled to end in August, but 400 is still owed (PAY-20).
        var loanId = await AddLoanAsync(shared, org, 400, 200, start: new DateTime(2026, 6, 1), end: new DateTime(2026, 8, 31));

        LoanLine(await GenerateAsync(shared, org), loanId).Should().Be(200);
    }

    [Fact]
    public async Task Overtime_Type_Multiplier_And_Last_Day_With_Time()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 24_000, new DateTime(2020, 1, 1));
        // 10 hours on the 30th at 15:00, holiday overtime at 2.0: 10 × 100 × 2 (PAY-27, PAY-28).
        await AddOvertimeAsync(shared, org, new DateTime(Year, Month, 30, 15, 0, 0), TimeSpan.FromHours(10), 2.0m);

        (await GenerateAsync(shared, org)).OvertimeAmount.Should().Be(2_000);
    }

    [Fact]
    public async Task Allowance_IsTaxable_False_Persisted_False()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        var hr = await shared.Api.AsAsync(org.Hr);

        var response = await hr.PostAsJsonAsync($"api/Payroll/employees/{org.EmployeeId}/configuration", new
        {
            employeeId = org.EmployeeId, basicSalary = 10_000, effectiveDate = "2020-01-01", currency = "EGP",
            includeSocialInsurance = false, paymentMethod = "Cash",
            allowances = new[] { new { nameAr = "وجبة", nameEn = "Meal", isTaxable = false, isSubjectToInsurance = false, amount = 500, isPercentage = false } },
            deductions = new[] { new { nameAr = "مرة", nameEn = "Once", isRecurring = false, amount = 100, isPercentage = false } }
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var stored = await Query(shared, async db => new
        {
            Allowance = await db.SalaryAllowances.IgnoreQueryFilters().SingleAsync(a => a.Salary.EmployeeId == org.EmployeeId),
            Deduction = await db.SalaryDeductions.IgnoreQueryFilters().SingleAsync(d => d.Salary.EmployeeId == org.EmployeeId),
            Multiplier = await db.Salaries.IgnoreQueryFilters().Where(s => s.EmployeeId == org.EmployeeId).Select(s => s.OvertimeMultiplier).SingleAsync()
        });
        stored.Allowance.IsTaxable.Should().BeFalse("DATA-14");
        stored.Allowance.IsSubjectToInsurance.Should().BeFalse();
        stored.Deduction.IsRecurring.Should().BeFalse();
        stored.Multiplier.Should().BeNull("PAY-28: no override unless HR sets one");
    }

    // ── fixture ──────────────────────────────────────────────

    private sealed record PayrollOrg(Guid OrganizationId, Guid BranchId, Guid EmployeeId, TestUser Hr);

    private static decimal LoanLine(Payslip payslip, Guid loanId) =>
        payslip.PayslipDeductions.Where(d => d.LoanId == loanId).Sum(d => d.Amount);

    private static Task<T> Query<T>(SharedWorld shared, Func<HrSystem.Infrustructure.Persistence.ApplicationDbContext, Task<T>> query) =>
        AttendanceTestData.QueryAsync(shared, query);

    private static async Task<PayrollOrg> PayrollOrgAsync(SharedWorld shared, bool deductAbsence = true, string countryCode = "EG")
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
                TenantId = orgId, CycleType = PayCycleType.MonthlyCalendar, DeductAbsence = deductAbsence
            });
            await db.SaveChangesAsync();
            return 0;
        });

        return new PayrollOrg(orgId, branchId, employee.Id, hr);
    }

    private static Task AddSalaryAsync(SharedWorld shared, PayrollOrg org, decimal basic, DateTime effective,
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

    private static Task PunchAsync(SharedWorld shared, PayrollOrg org, IEnumerable<int> days) => Query(shared, async db =>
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

    private static Task UpdateEmployeeAsync(SharedWorld shared, PayrollOrg org, Action<Employee> change) => Query(shared, async db =>
    {
        change(await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == org.EmployeeId));
        await db.SaveChangesAsync();
        return 0;
    });

    private static Task AddStatusAsync(SharedWorld shared, PayrollOrg org, params (Guid Status, DateTime From, DateTime? To)[] periods) =>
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

    private static Task<Guid> AddLoanAsync(SharedWorld shared, PayrollOrg org, decimal remaining, decimal monthly,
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

    private static Task AddVacationAsync(SharedWorld shared, PayrollOrg org, int from, int to, bool isPaid) => Query(shared, async db =>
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

    private static Task AddOvertimeAsync(SharedWorld shared, PayrollOrg org, DateTime date, TimeSpan hours, decimal multiplier) =>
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

    private static async Task<RequestType> RequestTypeAsync(HrSystem.Infrustructure.Persistence.ApplicationDbContext db, string code)
    {
        var type = await db.RequestTypes.IgnoreQueryFilters().FirstOrDefaultAsync(t => t.Code == code && !t.IsDeleted);
        if (type is not null) return type;
        type = new RequestType { Id = Guid.NewGuid(), Code = code, NameEn = code, NameAr = code };
        db.RequestTypes.Add(type);
        return type;
    }

    private static async Task<JsonElement> GenerateRawAsync(SharedWorld shared, PayrollOrg org, int month = Month,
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

    private static async Task<Payslip> GenerateAsync(SharedWorld shared, PayrollOrg org, int month = Month,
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
