using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Leave;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Requests;

/// <summary>
/// P5 / D-02 (MT-10): each organization owns its request sub-types (copied from the templates) and sets up the
/// 8 system request types for itself. REQ-08: the manager step is fixed on the request at submit.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class TenantRequestTypeTests
{
    private readonly SqlServerFixture _sql;

    public TenantRequestTypeTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task TenantA_Edits_VacationType_MaxDays_TenantB_Unchanged()
    {
        var shared = await _sql.WorldAsync();
        var custom = await CreateVacationTypeAsync(shared, shared.World.A, "MaxDays " + Suffix(), maxDays: 10);
        var nameEn = await QueryAsync(shared, db => db.VacationTypes.IgnoreQueryFilters().Where(t => t.Id == custom).Select(t => t.NameEn).SingleAsync());
        var sameNameInB = await CreateVacationTypeAsync(shared, shared.World.B, nameEn, maxDays: 10);
        var adminA = await shared.Api.AsAsync(shared.World.A.OrgAdmin);

        var update = await adminA.PutAsJsonAsync($"api/RequestTypes/vacation/{custom}", VacationBody(nameEn, 30, custom));
        update.StatusCode.Should().Be(HttpStatusCode.OK, await update.Content.ReadAsStringAsync());

        (await MaxDaysAsync(shared, custom)).Should().Be(30);
        (await MaxDaysAsync(shared, sameNameInB)).Should().Be(10, "organization B keeps its own vacation type");

        // Organization A cannot see or change B's row.
        var crossUpdate = await adminA.PutAsJsonAsync($"api/RequestTypes/vacation/{sameNameInB}", VacationBody(nameEn, 99, sameNameInB));
        crossUpdate.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await adminA.GetAsync($"api/RequestTypes/vacation/{sameNameInB}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await MaxDaysAsync(shared, sameNameInB)).Should().Be(10);
    }

    [Fact]
    public async Task Same_SubType_Name_In_Two_Tenants_Allowed()
    {
        var shared = await _sql.WorldAsync();
        var name = "Wedding " + Suffix();
        await CreateVacationTypeAsync(shared, shared.World.A, name, maxDays: 3);
        await CreateVacationTypeAsync(shared, shared.World.B, name, maxDays: 5);

        var again = await (await shared.Api.AsAsync(shared.World.A.OrgAdmin))
            .PostAsJsonAsync("api/RequestTypes/vacation", VacationBody(name, 3));
        again.StatusCode.Should().Be(HttpStatusCode.Conflict, "names are unique inside one organization");
    }

    [Fact]
    public async Task TenantA_Cannot_Submit_With_TenantB_VacationTypeId_400()
    {
        var shared = await _sql.WorldAsync();
        var typeInB = await AnnualLeaveAsync(shared, shared.World.B.OrganizationId);
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);

        var response = await SubmitVacationAsync(shared, employee, typeInB, NextWorkday(60));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Employee_Lists_Only_Own_Active_SubTypes()
    {
        var shared = await _sql.WorldAsync();
        var inactive = await CreateVacationTypeAsync(shared, shared.World.A, "Inactive " + Suffix(), maxDays: 2, isActive: false);
        var employee = await shared.Api.AsAsync(shared.World.A.User(RoleNames.Employee));

        var list = await Data(await employee.GetAsync("api/RequestTypes/vacation"));
        var ids = list.EnumerateArray().Select(t => t.GetProperty("id").GetGuid()).ToList();

        ids.Should().NotContain(inactive, "an employee sees only the types they can submit");
        ids.Should().NotContain(await AnnualLeaveAsync(shared, shared.World.B.OrganizationId));
        ids.Should().Contain(await AnnualLeaveAsync(shared, shared.World.A.OrganizationId));

        // HR sees the inactive one, to switch it back on.
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var hrIds = (await Data(await hr.GetAsync("api/RequestTypes/vacation"))).EnumerateArray().Select(t => t.GetProperty("id").GetGuid());
        hrIds.Should().Contain(inactive);
    }

    [Fact]
    public async Task Custom_VacationType_Created_Requested_Approved_Deducts_Balance()
    {
        var shared = await _sql.WorldAsync();
        var hajj = await CreateVacationTypeAsync(shared, shared.World.A, "Hajj " + Suffix(), maxDays: 10);
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var day = NextWorkday(30);

        var allocate = await hr.PostAsJsonAsync($"api/LeaveBalances/{employee.EmployeeId}", new
        {
            year = day.Year,
            allocations = new[] { new { vacationTypeId = hajj, allocatedDays = 10m } }
        });
        allocate.StatusCode.Should().Be(HttpStatusCode.OK, await allocate.Content.ReadAsStringAsync());

        var requestId = await SubmittedIdAsync(await SubmitVacationAsync(shared, employee, hajj, day));

        // The employee has no direct manager, so HR approves in one step.
        var approve = await hr.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/hr-approval", new { isApproved = true });
        approve.StatusCode.Should().Be(HttpStatusCode.OK, await approve.Content.ReadAsStringAsync());

        var used = await QueryAsync(shared, db => db.EmployeeLeaveBalances.IgnoreQueryFilters()
            .Where(b => b.EmployeeId == employee.EmployeeId && b.VacationTypeId == hajj && b.Year == day.Year)
            .Select(b => b.UsedDays).SingleAsync());
        used.Should().Be(1m);
    }

    [Fact]
    public async Task Deactivated_SubType_Pending_Requests_Still_Approvable_And_Used_SubType_Delete_Returns_409()
    {
        var shared = await _sql.WorldAsync();
        var name = "Study " + Suffix();
        var study = await CreateVacationTypeAsync(shared, shared.World.A, name, maxDays: 5, isPaid: false);
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var admin = await shared.Api.AsAsync(shared.World.A.OrgAdmin);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var day = NextWorkday(45);
        await AllocateAsync(hr, employee, study, day.Year, 5m);

        var requestId = await SubmittedIdAsync(await SubmitVacationAsync(shared, employee, study, day));

        // Used: deleting is refused, deactivating is the way.
        var delete = await admin.DeleteAsync($"api/RequestTypes/vacation/{study}");
        delete.StatusCode.Should().Be(HttpStatusCode.Conflict, await delete.Content.ReadAsStringAsync());
        var deactivate = await admin.PutAsJsonAsync($"api/RequestTypes/vacation/{study}", VacationBody(name, 5, study, isActive: false, isPaid: false));
        deactivate.StatusCode.Should().Be(HttpStatusCode.OK, await deactivate.Content.ReadAsStringAsync());

        // A new request on the inactive type is refused; the pending one is still approved.
        var again = await SubmitVacationAsync(shared, employee, study, NextWorkday(50));
        again.StatusCode.Should().Be(HttpStatusCode.BadRequest, await again.Content.ReadAsStringAsync());
        var approve = await hr.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/hr-approval", new { isApproved = true });
        approve.StatusCode.Should().Be(HttpStatusCode.OK, await approve.Content.ReadAsStringAsync());

        // A type nothing uses is deleted.
        var unused = await CreateVacationTypeAsync(shared, shared.World.A, "Unused " + Suffix(), maxDays: 1);
        (await admin.DeleteAsync($"api/RequestTypes/vacation/{unused}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await admin.GetAsync($"api/RequestTypes/vacation/{unused}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Disabled_RequestType_Hidden_From_Employee_And_Submit_Rejected()
    {
        var shared = await _sql.WorldAsync();
        var admin = await shared.Api.AsAsync(shared.World.A.OrgAdmin);
        var employeeUser = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var employee = await shared.Api.AsAsync(employeeUser);
        var annual = await AnnualLeaveAsync(shared, shared.World.A.OrganizationId);

        (await AvailableCodesAsync(employee)).Should().Contain("Vacation");

        await SetRequestTypeAsync(admin, "Vacation", enabled: false, requiresManager: true);
        try
        {
            (await AvailableCodesAsync(employee)).Should().NotContain("Vacation");
            var submit = await SubmitVacationAsync(shared, employeeUser, annual, NextWorkday(40));
            submit.StatusCode.Should().Be(HttpStatusCode.Forbidden, await submit.Content.ReadAsStringAsync());

            // The login response (mobile) leaves it out too.
            var login = await Data(await shared.Api.LoginAsync(employeeUser.Username, employeeUser.Password));
            login.GetProperty("branchRequestAccess").EnumerateArray()
                .Select(r => r.GetProperty("requestTypeCode").GetString()).Should().NotContain("Vacation");

            // Organization B is not affected.
            (await AvailableCodesAsync(await shared.Api.AsAsync(shared.World.B.User(RoleNames.Employee)))).Should().Contain("Vacation");
        }
        finally
        {
            await SetRequestTypeAsync(admin, "Vacation", enabled: true, requiresManager: true);
        }
    }

    [Fact]
    public async Task Tenant_RequiresManagerApproval_False_Skips_Manager_Step()
    {
        var shared = await _sql.WorldAsync();
        var admin = await shared.Api.AsAsync(shared.World.A.OrgAdmin);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var manager = shared.World.A.User(RoleNames.DepartmentManager);
        await QueryAsync(shared, db => db.Employees.IgnoreQueryFilters().Where(e => e.Id == employee.EmployeeId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.DirectManagerId, manager.EmployeeId)));
        var annual = await AnnualLeaveAsync(shared, shared.World.A.OrganizationId);
        await AllocateAsync(hr, employee, annual, NextWorkday(70).Year, 30m);
        await AllocateAsync(hr, employee, annual, NextWorkday(80).Year, 30m);

        // With the manager step (default), HR's approval on a pending request is the manager step only.
        var withStep = await SubmittedIdAsync(await SubmitVacationAsync(shared, employee, annual, NextWorkday(70)));
        (await hr.PostAsJsonAsync($"api/EmployeeRequests/{withStep}/hr-approval", new { isApproved = true })).EnsureSuccessStatusCode();
        (await StatusAsync(shared, withStep)).Should().Be(EmployeeRequestStatus.ManagerApproved);

        await SetRequestTypeAsync(admin, "Vacation", enabled: true, requiresManager: false);
        try
        {
            var noStep = await SubmittedIdAsync(await SubmitVacationAsync(shared, employee, annual, NextWorkday(80)));
            (await QueryAsync(shared, db => db.EmployeeRequests.IgnoreQueryFilters().Where(r => r.Id == noStep)
                .Select(r => r.RequiresManagerApproval).SingleAsync())).Should().BeFalse();

            var approve = await hr.PostAsJsonAsync($"api/EmployeeRequests/{noStep}/hr-approval", new { isApproved = true });
            approve.StatusCode.Should().Be(HttpStatusCode.OK, await approve.Content.ReadAsStringAsync());
            (await StatusAsync(shared, noStep)).Should().Be(EmployeeRequestStatus.Approved, "the organization turned the manager step off");
        }
        finally
        {
            await SetRequestTypeAsync(admin, "Vacation", enabled: true, requiresManager: true);
        }
    }

    [Fact]
    public async Task Employee_Cannot_Edit_Request_Settings_403_And_HRM_Reads_Only()
    {
        var shared = await _sql.WorldAsync();
        var employee = await shared.Api.AsAsync(shared.World.A.User(RoleNames.Employee));
        var hrm = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var body = new { types = Array.Empty<object>() };

        (await employee.GetAsync("api/request-settings/types")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await employee.PutAsJsonAsync("api/request-settings/types", body)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await employee.PostAsJsonAsync("api/RequestTypes/vacation", VacationBody("X " + Suffix(), 1))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var read = await hrm.GetAsync("api/request-settings/types");
        read.StatusCode.Should().Be(HttpStatusCode.OK, await read.Content.ReadAsStringAsync());
        (await Data(read)).EnumerateArray().Select(t => t.GetProperty("code").GetString()).Should().Contain(new[] { "Vacation", "Permission" });
        (await hrm.PutAsJsonAsync("api/request-settings/types", body)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await hrm.PostAsJsonAsync("api/RequestTypes/vacation", VacationBody("Y " + Suffix(), 1))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task SuperAdmin_Without_Organization_Manages_Templates()
    {
        var shared = await _sql.WorldAsync();
        var superAdmin = await shared.Api.AsAsync(shared.World.SuperAdmin);

        var list = await Data(await superAdmin.GetAsync("api/RequestTypes/vacation"));
        var templateIds = await QueryAsync(shared, db => db.VacationTypes.IgnoreQueryFilters()
            .Where(t => t.TenantId == Guid.Empty && !t.IsDeleted).Select(t => t.Id).ToListAsync());
        list.EnumerateArray().Select(t => t.GetProperty("id").GetGuid()).Should().BeEquivalentTo(templateIds,
            "with no organization selected the SuperAdmin sees the templates only");

        // A SuperAdmin acting for organization A edits A's rows.
        var forA = await shared.Api.AsAsync(shared.World.SuperAdmin, shared.World.A.OrganizationId);
        var listA = await Data(await forA.GetAsync("api/RequestTypes/vacation"));
        listA.EnumerateArray().Select(t => t.GetProperty("id").GetGuid())
            .Should().Contain(await AnnualLeaveAsync(shared, shared.World.A.OrganizationId)).And.NotContain(templateIds);
    }

    [Fact]
    public async Task Migration_Remaps_Existing_Request_Details_Per_Tenant()
    {
        await using var factory = new HrApiFactory(_sql.NewDatabaseConnectionString(), "Testing", seedDemoFlag: false);
        factory.Start();
        var world = await TenantFixture.BuildAsync(factory);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try
        {
            // Each organization's requests, balances and limits on its own copies, as the new code writes them.
            var loans = new List<Guid>();
            var corrections = new Dictionary<Guid, Guid>();
            foreach (var tenant in new[] { world.A, world.B })
            {
                var (loan, correction) = await SeedRequestDataAsync(db, tenant);
                loans.Add(loan);
                corrections[correction] = tenant.OrganizationId;
            }

            var before = await ReferencesAsync(db);
            before.Should().HaveCount(2 * 11);

            // Back to before P5 (Down: every row points to the shared types again), then the P5 data move (Up).
            var templates = await db.VacationTypes.IgnoreQueryFilters().CountAsync(t => t.TenantId == Guid.Empty);
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("P4_EmployeeStatusHistory");
            (await ScalarAsync(db, "SELECT COUNT(*) FROM [Requests].[VacationTypes]"))
                .Should().Be(templates, "before P5 only the shared types exist");
            await migrator.MigrateAsync();
            db.ChangeTracker.Clear();

            var after = await ReferencesAsync(db);
            after.Should().BeEquivalentTo(before, "every row keeps its organization and its type, now the organization's own copy");
            after.Should().OnlyContain(r => r.TypeTenant == r.OwnerTenant);

            foreach (var tenant in new[] { world.A.OrganizationId, world.B.OrganizationId })
            {
                (await db.VacationTypes.IgnoreQueryFilters().Where(t => t.TenantId == tenant).Select(t => t.NameEn).OrderBy(n => n).ToListAsync())
                    .Should().Equal(await db.VacationTypes.IgnoreQueryFilters().Where(t => t.TenantId == Guid.Empty).Select(t => t.NameEn).OrderBy(n => n).ToListAsync());
            }

            // REQ-08: requests in flight keep today's rule (only a Loan skips the manager step).
            var flags = await db.EmployeeRequests.IgnoreQueryFilters().ToDictionaryAsync(r => r.Id, r => r.RequiresManagerApproval);
            flags.Where(f => loans.Contains(f.Key)).Should().OnlyContain(f => !f.Value);
            flags.Where(f => !loans.Contains(f.Key)).Should().OnlyContain(f => f.Value);

            // The correction sub-type kept in the description moves to the organization's copy too.
            foreach (var (requestId, tenantId) in corrections)
            {
                var description = await db.EmployeeRequests.IgnoreQueryFilters().Where(r => r.Id == requestId).Select(r => r.Description).SingleAsync();
                var typeId = Guid.Parse(description!.Split(':')[1].Trim());
                (await db.AttendanceCorrectionTypes.IgnoreQueryFilters().Where(t => t.Id == typeId).Select(t => t.TenantId).SingleAsync())
                    .Should().Be(tenantId);
            }
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }

    [Fact]
    public async Task New_Org_SubTypes_Copied_From_Templates_On_Startup_Seed()
    {
        // The startup seed gives an organization without sub-types its copy (an organization created before P5 code).
        var (organizationId, _) = await TenantFixture.AddOrganizationWithUserAsync((await _sql.WorldAsync()).Factory);
        var shared = await _sql.WorldAsync();
        (await QueryAsync(shared, db => db.VacationTypes.IgnoreQueryFilters().CountAsync(t => t.TenantId == organizationId))).Should().Be(0);

        await using (var scope = shared.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            using (CurrentUser.SystemScope())
            {
                await RequestSubTypeProvisioning.AddForOrganizationAsync(db, organizationId, CancellationToken.None);
                await db.SaveChangesAsync();
                // Running it again adds nothing.
                await RequestSubTypeProvisioning.AddForOrganizationAsync(db, organizationId, CancellationToken.None);
                await db.SaveChangesAsync();
            }
        }

        var templates = await QueryAsync(shared, db => db.PermissionTypes.IgnoreQueryFilters()
            .Where(t => t.TenantId == Guid.Empty && !t.IsDeleted).Select(t => t.NameEn).OrderBy(n => n).ToListAsync());
        (await QueryAsync(shared, db => db.PermissionTypes.IgnoreQueryFilters()
            .Where(t => t.TenantId == organizationId).Select(t => t.NameEn).OrderBy(n => n).ToListAsync()))
            .Should().Equal(templates).And.NotBeEmpty();
    }

    // ── helpers ─────────────────────────────────────────────────────────────

    private sealed record ReferenceRow(string Table, Guid Row, Guid OwnerTenant, Guid TypeTenant, string TypeName);

    private static async Task<List<ReferenceRow>> ReferencesAsync(ApplicationDbContext db)
    {
        var rows = new List<ReferenceRow>();
        var requests = db.EmployeeRequests.IgnoreQueryFilters();
        var employees = db.Employees.IgnoreQueryFilters();

        rows.AddRange(await (from d in db.VacationRequestDetails.IgnoreQueryFilters()
                             join r in requests on d.EmployeeRequestId equals r.Id
                             join t in db.VacationTypes.IgnoreQueryFilters() on d.VacationTypeId equals t.Id
                             select new ReferenceRow("VacationDetail", d.Id, r.TenantId, t.TenantId, t.NameEn)).ToListAsync());
        rows.AddRange(await (from d in db.PermissionRequestDetails.IgnoreQueryFilters()
                             join r in requests on d.EmployeeRequestId equals r.Id
                             join t in db.PermissionTypes.IgnoreQueryFilters() on d.PermissionTypeId equals t.Id
                             select new ReferenceRow("PermissionDetail", d.Id, r.TenantId, t.TenantId, t.NameEn)).ToListAsync());
        rows.AddRange(await (from d in db.OvertimeRequestDetails.IgnoreQueryFilters()
                             join r in requests on d.EmployeeRequestId equals r.Id
                             join t in db.OvertimeTypes.IgnoreQueryFilters() on d.OvertimeTypeId equals t.Id
                             select new ReferenceRow("OvertimeDetail", d.Id, r.TenantId, t.TenantId, t.NameEn)).ToListAsync());
        rows.AddRange(await (from d in db.PersonalRequestDetails.IgnoreQueryFilters()
                             join r in requests on d.EmployeeRequestId equals r.Id
                             join t in db.PersonalTypes.IgnoreQueryFilters() on d.PersonalTypeId equals t.Id
                             select new ReferenceRow("PersonalDetail", d.Id, r.TenantId, t.TenantId, t.NameEn)).ToListAsync());
        rows.AddRange(await (from d in db.TrainingRequestDetails.IgnoreQueryFilters()
                             join r in requests on d.EmployeeRequestId equals r.Id
                             join t in db.TrainingTypes.IgnoreQueryFilters() on d.TrainingTypeId equals t.Id
                             select new ReferenceRow("TrainingDetail", d.Id, r.TenantId, t.TenantId, t.NameEn)).ToListAsync());
        rows.AddRange(await (from d in db.MiscellaneousRequestDetails.IgnoreQueryFilters()
                             join r in requests on d.EmployeeRequestId equals r.Id
                             join t in db.MiscellaneousTypes.IgnoreQueryFilters() on d.MiscellaneousTypeId equals t.Id
                             select new ReferenceRow("MiscDetail", d.Id, r.TenantId, t.TenantId, t.NameEn)).ToListAsync());
        rows.AddRange(await (from d in db.FeedbackRequestDetails.IgnoreQueryFilters()
                             join r in requests on d.EmployeeRequestId equals r.Id
                             join t in db.FeedbackTypes.IgnoreQueryFilters() on d.FeedbackTypeId equals t.Id
                             select new ReferenceRow("FeedbackDetail", d.Id, r.TenantId, t.TenantId, t.NameEn)).ToListAsync());
        rows.AddRange(await (from b in db.EmployeeLeaveBalances.IgnoreQueryFilters()
                             join e in employees on b.EmployeeId equals e.Id
                             join t in db.VacationTypes.IgnoreQueryFilters() on b.VacationTypeId equals t.Id
                             select new ReferenceRow("Balance", b.Id, e.TenantId, t.TenantId, t.NameEn)).ToListAsync());
        rows.AddRange(await (from x in db.EmployeeLeaveTransactions.IgnoreQueryFilters()
                             join e in employees on x.EmployeeId equals e.Id
                             join t in db.VacationTypes.IgnoreQueryFilters() on x.VacationTypeId equals t.Id
                             select new ReferenceRow("Transaction", x.Id, e.TenantId, t.TenantId, t.NameEn)).ToListAsync());
        rows.AddRange(await (from l in db.EmployeeVacationLimits.IgnoreQueryFilters()
                             join e in employees on l.EmployeeId equals e.Id
                             join t in db.VacationTypes.IgnoreQueryFilters() on l.VacationTypeId equals t.Id
                             select new ReferenceRow("VacationLimit", l.Id, e.TenantId, t.TenantId, t.NameEn)).ToListAsync());
        rows.AddRange(await (from l in db.EmployeePermissionLimits.IgnoreQueryFilters()
                             join e in employees on l.EmployeeId equals e.Id
                             join t in db.PermissionTypes.IgnoreQueryFilters() on l.PermissionTypeId equals t.Id
                             select new ReferenceRow("PermissionLimit", l.Id, e.TenantId, t.TenantId, t.NameEn)).ToListAsync());
        return rows;
    }

    /// <summary>One row of every kind that points to a sub-type, for one organization. Returns the loan and correction request ids.</summary>
    private static async Task<(Guid Loan, Guid Correction)> SeedRequestDataAsync(ApplicationDbContext db, TestTenant tenant)
    {
        var employeeId = tenant.User(RoleNames.Employee).EmployeeId!.Value;
        var org = tenant.OrganizationId;
        var branch = tenant.Branch1.Id;
        var codes = await db.RequestTypes.IgnoreQueryFilters().ToDictionaryAsync(t => t.Code, t => t.Id);

        async Task<Guid> Own<T>(IQueryable<T> set, string nameEn) where T : class, IRequestSubType =>
            (await set.IgnoreQueryFilters().Where(t => t.TenantId == org && t.NameEn == nameEn).Select(t => t.Id).SingleAsync());

        EmployeeRequest Request(string code, string title, bool requiresManager = true) => new()
        {
            Id = Guid.NewGuid(), TenantId = org, BranchId = branch, EmployeeId = employeeId, RequestTypeId = codes[code],
            Title = title, Status = EmployeeRequestStatus.Pending, RequiresManagerApproval = requiresManager
        };

        var annual = await Own(db.VacationTypes, "Annual Leave");
        var late = await Own(db.PermissionTypes, "Late Arrival");

        var vacation = Request("Vacation", "Vacation");
        vacation.VacationDetail = new VacationRequestDetail { EmployeeRequestId = vacation.Id, VacationTypeId = annual, TotalDays = 1 };
        var permission = Request("Permission", "Permission");
        permission.PermissionDetail = new PermissionRequestDetail
        {
            EmployeeRequestId = permission.Id, PermissionTypeId = late, PermissionDate = DateTime.UtcNow.Date, TotalHours = 1, Reason = "x"
        };
        var overtime = Request("OverTime", "Overtime");
        overtime.OvertimeDetail = new OvertimeRequestDetail
        {
            EmployeeRequestId = overtime.Id, OvertimeTypeId = await Own(db.OvertimeTypes, "Regular Overtime"),
            OvertimeDate = DateTime.UtcNow.Date, PlannedHours = TimeSpan.FromHours(2)
        };
        var loan = Request("Personal", "Loan", requiresManager: false);
        loan.PersonalDetail = new PersonalRequestDetail { EmployeeRequestId = loan.Id, PersonalTypeId = await Own(db.PersonalTypes, "Loan"), Reason = "x" };
        var training = Request("Training", "Training");
        training.TrainingDetail = new TrainingRequestDetail { EmployeeRequestId = training.Id, TrainingTypeId = await Own(db.TrainingTypes, "Online Learning"), TrainingName = "x", TrainingStartDate = DateTime.UtcNow.Date, TrainingEndDate = DateTime.UtcNow.Date };
        var misc = Request("Miscellaneous", "Misc");
        misc.MiscellaneousDetail = new MiscellaneousRequestDetail { EmployeeRequestId = misc.Id, MiscellaneousTypeId = await Own(db.MiscellaneousTypes, "Other") };
        var feedback = Request("Feedback", "Feedback");
        feedback.FeedbackDetail = new FeedbackRequestDetail
        {
            EmployeeRequestId = feedback.Id, FeedbackTypeId = await Own(db.FeedbackTypes, "Recognition"), FeedbackContent = "x"
        };
        var correction = Request("AttendanceCorrection", "Correction");
        correction.Description = "AttendanceCorrectionTypeId: " + await Own(db.AttendanceCorrectionTypes, "Add Missing Check-in");

        db.EmployeeRequests.AddRange(vacation, permission, overtime, loan, training, misc, feedback, correction);

        var balance = new EmployeeLeaveBalance
        {
            EmployeeId = employeeId, VacationTypeId = annual, Year = 2030, AllocatedDays = 21, UsedDays = 1, TenantId = org, BranchId = branch
        };
        db.EmployeeLeaveBalances.Add(balance);
        db.EmployeeLeaveTransactions.Add(new EmployeeLeaveTransaction
        {
            EmployeeLeaveBalanceId = balance.Id, EmployeeId = employeeId, VacationTypeId = annual, Year = 2030,
            TransactionType = LeaveTransactionType.Deduction, DaysChanged = -1, BalanceAfter = 20, TenantId = org, BranchId = branch
        });
        db.EmployeeVacationLimits.Add(new EmployeeVacationLimit { EmployeeId = employeeId, VacationTypeId = annual, MaxDaysPerYear = 21, TenantId = org });
        db.EmployeePermissionLimits.Add(new EmployeePermissionLimit { EmployeeId = employeeId, PermissionTypeId = late, MaxHoursPerMonth = 4, TenantId = org });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return (loan.Id, correction.Id);
    }

    private static async Task<int> ScalarAsync(ApplicationDbContext db, string sql)
    {
        var connection = db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private static int _suffix;

    private static string Suffix() => Interlocked.Increment(ref _suffix) + "-" + Guid.NewGuid().ToString("N")[..6];

    private static object VacationBody(string name, int maxDays, Guid? id = null, bool isActive = true, bool isPaid = true) => new
    {
        id, nameAr = name + " ع", nameEn = name, description = "D-02 test", isPaid, requiresManagerApproval = true,
        requireAttachment = false, isActive, sortOrder = 50, maxDaysPerYear = maxDays
    };

    private static async Task<Guid> CreateVacationTypeAsync(
        SharedWorld shared, TestTenant tenant, string name, int maxDays, bool isActive = true, bool isPaid = true)
    {
        var admin = await shared.Api.AsAsync(tenant.OrgAdmin);
        var response = await admin.PostAsJsonAsync("api/RequestTypes/vacation", VacationBody(name, maxDays, null, isActive, isPaid));
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var id = (await Data(response)).GetProperty("id").GetGuid();
        (await QueryAsync(shared, db => db.VacationTypes.IgnoreQueryFilters().Where(t => t.Id == id).Select(t => t.TenantId).SingleAsync()))
            .Should().Be(tenant.OrganizationId, "a type created by an organization's admin belongs to that organization");
        return id;
    }

    private static Task<int?> MaxDaysAsync(SharedWorld shared, Guid id) =>
        QueryAsync(shared, db => db.VacationTypes.IgnoreQueryFilters().Where(t => t.Id == id).Select(t => t.MaxDaysPerYear).SingleAsync());

    private static Task<Guid> AnnualLeaveAsync(SharedWorld shared, Guid organizationId) =>
        QueryAsync(shared, db => db.VacationTypes.IgnoreQueryFilters()
            .Where(t => t.TenantId == organizationId && t.NameEn == "Annual Leave").Select(t => t.Id).SingleAsync());

    private static Task<EmployeeRequestStatus> StatusAsync(SharedWorld shared, Guid requestId) =>
        QueryAsync(shared, db => db.EmployeeRequests.IgnoreQueryFilters().Where(r => r.Id == requestId).Select(r => r.Status).SingleAsync());

    private static async Task AllocateAsync(HttpClient hr, TestUser employee, Guid vacationTypeId, int year, decimal days)
    {
        var response = await hr.PostAsJsonAsync($"api/LeaveBalances/{employee.EmployeeId}", new
        {
            year,
            allocations = new[] { new { vacationTypeId, allocatedDays = days } }
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static async Task<HttpResponseMessage> SubmitVacationAsync(SharedWorld shared, TestUser employee, Guid vacationTypeId, DateTime day)
    {
        var client = await shared.Api.AsAsync(employee);
        return await client.PostAsync("api/EmployeeRequests/vacation", new MultipartFormDataContent
        {
            { new StringContent("D-02 vacation"), "Title" },
            { new StringContent(day.ToString("yyyy-MM-dd")), "StartDate" },
            { new StringContent(day.ToString("yyyy-MM-dd")), "EndDate" },
            { new StringContent(vacationTypeId.ToString()), "VacationTypeId" },
            { new StringContent("1"), "TotalDays" }
        });
    }

    private static async Task<Guid> SubmittedIdAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await Data(response)).GetProperty("id").GetGuid();
    }

    private static async Task<List<string?>> AvailableCodesAsync(HttpClient client)
    {
        var response = await client.GetAsync("api/EmployeeRequests/available");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await Data(response)).EnumerateArray().Select(r => r.GetProperty("requestTypeCode").GetString()).ToList();
    }

    private static async Task SetRequestTypeAsync(HttpClient admin, string code, bool enabled, bool requiresManager)
    {
        var settings = await Data(await admin.GetAsync("api/request-settings/types"));
        var type = settings.EnumerateArray().Single(t => t.GetProperty("code").GetString() == code);
        var response = await admin.PutAsJsonAsync("api/request-settings/types", new
        {
            types = new[]
            {
                new
                {
                    requestTypeId = type.GetProperty("requestTypeId").GetGuid(), isEnabled = enabled,
                    requiresManagerApproval = requiresManager, requireAttachment = false,
                    displayNameAr = (string?)null, displayNameEn = (string?)null, sortOrder = type.GetProperty("sortOrder").GetInt32()
                }
            }
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static DateTime NextWorkday(int daysAhead)
    {
        var day = DateTime.UtcNow.Date.AddDays(daysAhead);
        while (day.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday)
            day = day.AddDays(1);
        return day;
    }

    private static async Task<JsonElement> Data(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue($"{(int)response.StatusCode} {text}");
        var root = JsonDocument.Parse(text).RootElement;
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data) ? data : root;
    }

    private static async Task<T> QueryAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> query)
    {
        using var scope = shared.Factory.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }
}
