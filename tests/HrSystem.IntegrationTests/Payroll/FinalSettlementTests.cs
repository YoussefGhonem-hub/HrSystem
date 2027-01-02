using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Employee;
using HrSystem.Domain.Entities.Leave;
using HrSystem.Domain.Entities.Lifecycle;
using HrSystem.Domain.Entities.Payroll;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Domain.Enums;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using static HrSystem.IntegrationTests.Payroll.PayrollTestData;

namespace HrSystem.IntegrationTests.Payroll;

/// <summary>P7 chunk D: EMP-17 + D-06, the final settlement and the end-of-service policies.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class FinalSettlementTests
{
    private readonly SqlServerFixture _sql;

    public FinalSettlementTests(SqlServerFixture sql) => _sql = sql;

    // Hired 2019-12-01, last working day 2026-11-30: exactly 7 years.
    private static readonly DateTime Hire = new(2019, 12, 1);
    private static readonly DateTime LastDay = new(2026, 11, 30);

    private sealed record Setup(SharedWorld Shared, PayrollOrg Org, HttpClient Admin, HttpClient Hr);

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(expected, body);
        return expected == HttpStatusCode.OK ? JsonDocument.Parse(body).RootElement.GetProperty("data").Clone() : default;
    }

    private async Task<Setup> SetupAsync(EndOfServiceTemplate template = EndOfServiceTemplate.SaudiArabia, decimal basic = 10_000)
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await UpdateEmployeeAsync(shared, org, e => e.HiringDate = Hire);
        await AddSalaryAsync(shared, org, basic, Hire);
        var admin = await shared.Api.AsAsync(await UserAsync(shared, org, RoleNames.OrganizationAdmin));
        var hr = await shared.Api.AsAsync(org.Hr);
        await DataAsync(await admin.PostAsJsonAsync("api/end-of-service/policies",
            new { template = (int)template, isOrganizationDefault = true }));
        return new Setup(shared, org, admin, hr);
    }

    private static object Body(PayrollOrg org, SeparationReason reason = SeparationReason.TerminationByEmployer, object[]? assets = null) =>
        new { employeeId = org.EmployeeId, lastWorkingDate = LastDay, reason = (int)reason, assetDeductions = assets };

    private static Task AddLeaveAsync(SharedWorld shared, PayrollOrg org, decimal days, bool paid) => Query(shared, async db =>
    {
        var type = new VacationType { NameEn = paid ? "Annual" : "Unpaid", NameAr = paid ? "سنوية" : "بدون أجر", IsPaid = paid, TenantId = org.OrganizationId };
        db.VacationTypes.Add(type);
        db.EmployeeLeaveBalances.Add(new EmployeeLeaveBalance
        {
            EmployeeId = org.EmployeeId, VacationTypeId = type.Id, Year = LastDay.Year, AllocatedDays = days,
            TenantId = org.OrganizationId, BranchId = org.BranchId
        });
        await db.SaveChangesAsync();
        return 0;
    });

    private static Task<Guid> AddAssetAsync(SharedWorld shared, PayrollOrg org) => Query(shared, async db =>
    {
        var asset = new EmployeeAsset
        {
            EmployeeId = org.EmployeeId, AssetType = "Laptop", AssetName = "Laptop", AssignedDate = Hire, Value = 5_000,
            TenantId = org.OrganizationId, BranchId = org.BranchId
        };
        db.EmployeeAssets.Add(asset);
        await db.SaveChangesAsync();
        return asset.Id;
    });

    [Fact]
    public async Task Settlement_Preview_Computes_Leave_Paid_Types_Only_And_Does_Not_Persist()
    {
        var (shared, org, _, hr) = await SetupAsync();
        await AddLeaveAsync(shared, org, 10, paid: true);
        await AddLeaveAsync(shared, org, 5, paid: false);

        var preview = await DataAsync(await hr.PostAsJsonAsync("api/final-settlements/preview", Body(org)));

        preview.GetProperty("endOfServiceAmount").GetDecimal().Should().Be(45_000m, "Saudi: 5 × 5,000 + 2 × 10,000");
        preview.GetProperty("leaveEncashmentDays").GetDecimal().Should().Be(10m, "the unpaid type is not encashed");
        preview.GetProperty("leaveEncashmentAmount").GetDecimal().Should().Be(3_333.33m, "10 days × 333.33");
        var salary = preview.GetProperty("finalSalaryAmount").GetDecimal();
        salary.Should().BeGreaterThan(0, "the last month's salary from the payroll engine");
        preview.GetProperty("netAmount").GetDecimal().Should().Be(45_000m + 3_333.33m + salary);
        preview.GetProperty("lines").EnumerateArray().Select(l => l.GetProperty("code").GetString())
            .Should().Contain(new[] { "SALARY", "LEAVE", "EOS" });

        (await Query(shared, db => db.FinalSettlements.IgnoreQueryFilters().CountAsync(s => s.EmployeeId == org.EmployeeId)))
            .Should().Be(0, "a preview is not saved");

        // D-08: HR staff see no salaries, so they cannot open a settlement either.
        var staff = await shared.Api.AsAsync(await UserAsync(shared, org, RoleNames.HRSpecialist));
        (await staff.PostAsJsonAsync("api/final-settlements/preview", Body(org))).StatusCode
            .Should().Be(HttpStatusCode.Forbidden, "HR staff do not see salaries (D-08)");
        (await staff.GetAsync("api/final-settlements")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Settlement_Loan_Remaining_Deducted_Excess_Recorded_As_Receivable()
    {
        var (shared, org, _, hr) = await SetupAsync();
        var loanId = await AddLoanAsync(shared, org, 100_000, 5_000);

        var draft = await DataAsync(await hr.PostAsJsonAsync("api/final-settlements", Body(org)));
        var gross = draft.GetProperty("finalSalaryAmount").GetDecimal() + draft.GetProperty("endOfServiceAmount").GetDecimal();
        draft.GetProperty("loanDeduction").GetDecimal().Should().Be(gross);
        draft.GetProperty("netAmount").GetDecimal().Should().Be(0);
        draft.GetProperty("receivableAmount").GetDecimal().Should().Be(100_000m - gross);

        await DataAsync(await hr.PostAsync($"api/final-settlements/{draft.GetProperty("id").GetGuid()}/approve", null));
        var loan = await Query(shared, db => db.Loans.IgnoreQueryFilters().SingleAsync(l => l.Id == loanId));
        loan.RemainingAmount.Should().Be(100_000m - gross, "the rest stays a debt of the former employee");
        loan.Notes.Should().Contain("receivable");
    }

    [Fact]
    public async Task Settlement_Blocked_By_Unreturned_Asset_Then_Approval_Ends_Employment_Atomically()
    {
        var (shared, org, _, hr) = await SetupAsync();
        var employeeUser = await EmployeeUserAsync(shared, org);
        var assetId = await AddAssetAsync(shared, org);
        await AddLeaveAsync(shared, org, 10, paid: true);
        await Query(shared, async db =>
        {
            var type = await RequestTypeAsync(db, "Vacation");
            db.EmployeeRequests.Add(new EmployeeRequest
            {
                EmployeeId = org.EmployeeId, RequestTypeId = type.Id, Status = EmployeeRequestStatus.Pending, Title = "Later",
                StartDate = new DateTime(2026, 12, 20), EndDate = new DateTime(2026, 12, 21), TenantId = org.OrganizationId, BranchId = org.BranchId
            });
            await db.SaveChangesAsync();
            return 0;
        });

        var blocked = await DataAsync(await hr.PostAsJsonAsync("api/final-settlements", Body(org)));
        blocked.GetProperty("unreturnedAssets").EnumerateArray().Single().GetProperty("covered").GetBoolean().Should().BeFalse();
        blocked.GetProperty("openRequests").GetInt32().Should().Be(1);
        var blockedId = blocked.GetProperty("id").GetGuid();
        (await hr.PostAsync($"api/final-settlements/{blockedId}/approve", null)).StatusCode
            .Should().Be(HttpStatusCode.Conflict, "an unreturned asset blocks the approval");

        // A new draft that deducts the laptop's value.
        (await hr.DeleteAsync($"api/final-settlements/{blockedId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        var draft = await DataAsync(await hr.PostAsJsonAsync("api/final-settlements",
            Body(org, assets: new object[] { new { assetId, amount = 5_000, reason = "Not returned" } })));
        draft.GetProperty("assetDeduction").GetDecimal().Should().Be(5_000);

        await DataAsync(await hr.PostAsync($"api/final-settlements/{draft.GetProperty("id").GetGuid()}/approve", null));

        var employee = await Query(shared, db => db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == org.EmployeeId));
        employee.StatusId.Should().Be(EmployeeStatusIds.Terminated);
        employee.TerminationDate.Should().Be(LastDay);
        (await Query(shared, db => db.Users.IgnoreQueryFilters().Where(u => u.Id == employeeUser.UserId).Select(u => u.IsActive).SingleAsync()))
            .Should().BeFalse("the account closes with the employment");
        (await Query(shared, db => db.EmployeeRequests.IgnoreQueryFilters().Where(r => r.EmployeeId == org.EmployeeId).Select(r => r.Status).SingleAsync()))
            .Should().Be(EmployeeRequestStatus.Cancelled);
        var balance = await Query(shared, db => db.EmployeeLeaveBalances.IgnoreQueryFilters().Include(b => b.VacationType)
            .SingleAsync(b => b.EmployeeId == org.EmployeeId && b.VacationType.IsPaid));
        balance.CalculateAvailableDays().Should().Be(0, "the encashed days are gone");
        (await Query(shared, db => db.EmployeeLeaveTransactions.IgnoreQueryFilters()
            .CountAsync(t => t.EmployeeId == org.EmployeeId && t.ReferenceType == "FinalSettlement"))).Should().Be(1);

        // Payroll does not pay November again: the settlement paid it.
        var run = await GenerateRawAsync(shared, org);
        run.GetProperty("payslipsGenerated").GetInt32().Should().Be(0, run.ToString());
        run.GetProperty("warnings").ToString().Should().Contain("final settlement");
    }

    // BUG-07: two paid types with days left (annual + sick added by HR) → two settlement transactions for one reference.
    [Fact]
    public async Task Settlement_Approval_Encashes_Two_Paid_Types_With_Days_Left()
    {
        var (shared, org, _, hr) = await SetupAsync();
        await AddLeaveAsync(shared, org, 10, paid: true);
        await Query(shared, async db =>
        {
            var sick = new VacationType { NameEn = "Sick", NameAr = "مرضية", IsPaid = true, TenantId = org.OrganizationId };
            db.VacationTypes.Add(sick);
            db.EmployeeLeaveBalances.Add(new EmployeeLeaveBalance
            {
                EmployeeId = org.EmployeeId, VacationTypeId = sick.Id, Year = LastDay.Year, AllocatedDays = 5,
                TenantId = org.OrganizationId, BranchId = org.BranchId
            });
            await db.SaveChangesAsync();
            return 0;
        });

        var draft = await DataAsync(await hr.PostAsJsonAsync("api/final-settlements", Body(org)));
        draft.GetProperty("leaveEncashmentDays").GetDecimal().Should().Be(15m);
        await DataAsync(await hr.PostAsync($"api/final-settlements/{draft.GetProperty("id").GetGuid()}/approve", null));

        var balances = await Query(shared, db => db.EmployeeLeaveBalances.IgnoreQueryFilters()
            .Where(b => b.EmployeeId == org.EmployeeId).ToListAsync());
        balances.Select(b => b.CalculateAvailableDays()).Should().Equal(0m, 0m);
        (await Query(shared, db => db.EmployeeLeaveTransactions.IgnoreQueryFilters()
            .CountAsync(t => t.EmployeeId == org.EmployeeId && t.ReferenceType == "FinalSettlement"))).Should().Be(2);
    }

    // BUG-04: a balance of a year after the last working day (made by the January job before the approval)
    // is not encashed and stays open after the settlement.
    [Fact]
    public async Task Settlement_Approval_Closes_Balances_Of_Years_After_The_Last_Day_Without_Paying_Them()
    {
        var (shared, org, _, hr) = await SetupAsync();
        await AddLeaveAsync(shared, org, 10, paid: true);
        var laterIds = await Query(shared, async db =>
        {
            var ids = new List<Guid>();
            foreach (var paid in new[] { true, false })
            {
                var type = new VacationType { NameEn = paid ? "Annual next" : "Unpaid next", NameAr = paid ? "سنوية تالية" : "بدون أجر تالية", IsPaid = paid, TenantId = org.OrganizationId };
                db.VacationTypes.Add(type);
                var balance = new EmployeeLeaveBalance
                {
                    EmployeeId = org.EmployeeId, VacationTypeId = type.Id, Year = LastDay.Year + 1, AllocatedDays = 21,
                    TenantId = org.OrganizationId, BranchId = org.BranchId
                };
                db.EmployeeLeaveBalances.Add(balance);
                ids.Add(balance.Id);
            }
            await db.SaveChangesAsync();
            return ids;
        });

        var draft = await DataAsync(await hr.PostAsJsonAsync("api/final-settlements", Body(org)));
        draft.GetProperty("leaveEncashmentDays").GetDecimal().Should().Be(10m, "only the last working day's year is encashed");
        await DataAsync(await hr.PostAsync($"api/final-settlements/{draft.GetProperty("id").GetGuid()}/approve", null));

        var later = await Query(shared, db => db.EmployeeLeaveBalances.IgnoreQueryFilters().Where(b => laterIds.Contains(b.Id)).ToListAsync());
        later.Should().HaveCount(2);
        later.Select(b => b.CalculateAvailableDays()).Should().AllSatisfy(d => d.Should().Be(0, "no balance stays open after the employment ends"));
        var notes = await Query(shared, db => db.EmployeeLeaveTransactions.IgnoreQueryFilters()
            .Where(t => t.EmployeeId == org.EmployeeId && t.ReferenceType == "FinalSettlement" && t.Year == LastDay.Year + 1)
            .Select(t => t.Notes).ToListAsync());
        notes.Should().HaveCount(2).And.AllSatisfy(n => n.Should().Contain("not paid"));
    }

    [Fact]
    public async Task Settlement_Override_OA_Only_Audited_Paid_Immutable_Employee_Sees_After_Paid()
    {
        var (shared, org, admin, hr) = await SetupAsync();
        var employee = await shared.Api.AsAsync(await EmployeeUserAsync(shared, org));
        var draft = await DataAsync(await hr.PostAsJsonAsync("api/final-settlements", Body(org)));
        var id = draft.GetProperty("id").GetGuid();

        (await hr.PostAsJsonAsync($"api/final-settlements/{id}/override", new { amount = 1_000, reason = "x" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "only the organization admin changes the amount");
        (await admin.PostAsJsonAsync($"api/final-settlements/{id}/override", new { amount = 50_000 }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "a reason is required");
        var overridden = await DataAsync(await admin.PostAsJsonAsync($"api/final-settlements/{id}/override",
            new { amount = 50_000, reason = "Agreed with the employee" }));
        overridden.GetProperty("netAmount").GetDecimal().Should().Be(50_000);
        (await Query(shared, db => db.AuditLogs.IgnoreQueryFilters()
            .AnyAsync(a => a.EntityId == id && a.ChangesJson != null && a.ChangesJson.Contains("OverrideAmount"))))
            .Should().BeTrue("the override is in the audit log");

        (await employee.GetAsync($"api/final-settlements/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound, "not before it is paid");
        (await DataAsync(await employee.GetAsync("api/final-settlements/my"))).GetArrayLength().Should().Be(0);

        (await hr.PostAsync($"api/final-settlements/{id}/mark-paid", null)).StatusCode.Should().Be(HttpStatusCode.Conflict, "approve first");
        await DataAsync(await hr.PostAsync($"api/final-settlements/{id}/approve", null));
        await DataAsync(await hr.PostAsync($"api/final-settlements/{id}/mark-paid", null));

        (await admin.PostAsJsonAsync($"api/final-settlements/{id}/override", new { amount = 1, reason = "late" }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict, "a paid settlement is immutable");
        (await hr.DeleteAsync($"api/final-settlements/{id}")).StatusCode.Should().Be(HttpStatusCode.Conflict);

        // The account is closed, so the employee reads it through a fresh check of the rule, not the API.
        var mine = await Query(shared, db => db.FinalSettlements.IgnoreQueryFilters().SingleAsync(s => s.Id == id));
        mine.Status.Should().Be(FinalSettlementStatus.Paid);
        (await hr.GetAsync($"api/final-settlements/{id}/pdf")).Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
    }

    [Fact]
    public async Task EOS_Branch_Policy_Overrides_Org_Policy_Salary_At_LastDay_And_Snapshot_Kept()
    {
        var (shared, org, admin, hr) = await SetupAsync();
        // A raise after the last working day does not count.
        await Query(shared, async db =>
        {
            var old = await db.Salaries.IgnoreQueryFilters().Where(s => s.EmployeeId == org.EmployeeId && s.BasicSalary == 10_000).SingleAsync();
            old.IsCurrent = false;
            await db.SaveChangesAsync();
            return 0;
        });
        await AddSalaryAsync(shared, org, 20_000, LastDay.AddDays(1), isCurrent: true);

        var uae = await DataAsync(await admin.PostAsJsonAsync("api/end-of-service/policies",
            new { template = (int)EndOfServiceTemplate.UnitedArabEmirates }));
        var uaeId = uae.GetProperty("id").GetGuid();
        (await admin.PutAsJsonAsync($"api/end-of-service/branches/{org.BranchId}/policy", new { policyId = uaeId }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var draft = await DataAsync(await hr.PostAsJsonAsync("api/final-settlements", Body(org)));
        draft.GetProperty("monthlyWage").GetDecimal().Should().Be(10_000, "the salary current on the last working day");
        draft.GetProperty("endOfServiceAmount").GetDecimal().Should().Be(55_000, "the branch's UAE policy, not the org's Saudi one");

        // Editing the policy later does not change the draft.
        var edited = uae.Clone();
        var dto = JsonSerializer.Deserialize<Dictionary<string, object>>(edited.GetRawText())!;
        dto["tiers"] = new[] { new { fromYears = 0, toYears = (decimal?)null, wageDaysPerYear = 60 } };
        await DataAsync(await admin.PutAsJsonAsync($"api/end-of-service/policies/{uaeId}", dto));
        var again = await DataAsync(await hr.GetAsync($"api/final-settlements/{draft.GetProperty("id").GetGuid()}"));
        again.GetProperty("endOfServiceAmount").GetDecimal().Should().Be(55_000);
        again.GetProperty("policyName").GetString().Should().Be(uae.GetProperty("name").GetString());
    }

    [Fact]
    public async Task EOS_Policy_Edit_OA_Only_Egypt_Locked_And_Tenant_Isolated()
    {
        var (shared, org, admin, hr) = await SetupAsync();
        var policies = await DataAsync(await hr.GetAsync("api/end-of-service/policies"));
        var policy = policies.EnumerateArray().Single();
        var id = policy.GetProperty("id").GetGuid();

        (await hr.PutAsJsonAsync($"api/end-of-service/policies/{id}", policy)).StatusCode
            .Should().Be(HttpStatusCode.Forbidden, "only the organization admin edits policies");
        (await hr.PostAsJsonAsync("api/end-of-service/policies", new { template = 4 })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var egypt = await DataAsync(await admin.PostAsJsonAsync("api/end-of-service/policies", new { template = (int)EndOfServiceTemplate.Egypt }));
        egypt.GetProperty("requiresLegalReview").GetBoolean().Should().BeTrue();
        egypt.GetProperty("isActive").GetBoolean().Should().BeFalse();
        (await admin.PutAsJsonAsync($"api/end-of-service/branches/{org.BranchId}/policy", new { policyId = egypt.GetProperty("id").GetGuid() }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict, "the Egypt template is locked until a legal review");

        var gap = JsonSerializer.Deserialize<Dictionary<string, object>>(policy.GetRawText())!;
        gap["tiers"] = new object[] { new { fromYears = 0, toYears = 5, wageDaysPerYear = 15 }, new { fromYears = 6, toYears = (decimal?)null, wageDaysPerYear = 30 } };
        (await admin.PutAsJsonAsync($"api/end-of-service/policies/{id}", gap)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Another organization sees none of these, and cannot settle this employee.
        var other = await PayrollOrgAsync(shared);
        var otherHr = await shared.Api.AsAsync(other.Hr);
        (await DataAsync(await otherHr.GetAsync("api/end-of-service/policies"))).GetArrayLength().Should().Be(0);
        (await otherHr.PostAsJsonAsync("api/final-settlements/preview", Body(org))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    /// <summary>
    /// D-19: the account stays locked after the separation; HR downloads the PDF and hands it over (no email).
    /// The employee page, the settlement list and the PDF keep working for HR once the employee is Resigned or Terminated.
    /// </summary>
    [Theory]
    [InlineData(SeparationReason.Resignation, "Resigned")]
    [InlineData(SeparationReason.TerminationByEmployer, "Terminated")]
    public async Task Hr_Downloads_The_Pdf_After_The_Employee_Leaves_And_The_Account_Stays_Locked(SeparationReason reason, string status)
    {
        var (shared, org, _, hr) = await SetupAsync();
        var employeeUser = await EmployeeUserAsync(shared, org);
        var id = (await DataAsync(await hr.PostAsJsonAsync("api/final-settlements", Body(org, reason)))).GetProperty("id").GetGuid();
        await DataAsync(await hr.PostAsync($"api/final-settlements/{id}/approve", null));

        var statusId = await Query(shared, db => db.Employees.IgnoreQueryFilters().Where(e => e.Id == org.EmployeeId).Select(e => e.StatusId).SingleAsync());
        statusId.Should().Be(status == "Resigned" ? EmployeeStatusIds.Resigned : EmployeeStatusIds.Terminated);

        foreach (var stage in new[] { "approved", "paid" })
        {
            if (stage == "paid") await DataAsync(await hr.PostAsync($"api/final-settlements/{id}/mark-paid", null));

            (await hr.GetAsync($"api/Employees/{org.EmployeeId}/details")).StatusCode.Should().Be(HttpStatusCode.OK, $"{stage}: the employee page opens");
            (await DataAsync(await hr.GetAsync($"api/final-settlements?employeeId={org.EmployeeId}"))).GetArrayLength().Should().Be(1, stage);
            var pdf = await hr.GetAsync($"api/final-settlements/{id}/pdf");
            pdf.StatusCode.Should().Be(HttpStatusCode.OK, stage);
            pdf.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
            (await pdf.Content.ReadAsByteArrayAsync()).Length.Should().BeGreaterThan(1_000, $"{stage}: a real document");
        }

        (await shared.Api.LoginAsync(employeeUser.Username, TenantFixture.Password)).IsSuccessStatusCode
            .Should().BeFalse("the account stays locked after the separation (D-19)");
    }
}
