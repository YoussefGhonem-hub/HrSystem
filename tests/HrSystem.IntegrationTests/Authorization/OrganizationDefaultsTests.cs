using System.Net.Http.Json;
using FluentAssertions;
using HrSystem.Application.Features.Organizations.Common;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using System.Net;
using HrSystem.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>
/// ORG-02: a new organization starts with payroll settings and its own request sub-types (D-02), and every new branch starts with an attendance
/// setting and one request setting per active request type, so the organization works without manual setup.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class OrganizationDefaultsTests
{
    private readonly SqlServerFixture _sql;

    public OrganizationDefaultsTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task New_Organization_Starts_With_Payroll_Attendance_And_Request_Settings()
    {
        var shared = await _sql.WorldAsync();
        var countryId = await QueryAsync(shared, db => db.Countries.IgnoreQueryFilters().Select(c => c.Id).FirstAsync());
        var code = "OD" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();

        var response = await (await shared.Api.AsAsync(shared.World.SuperAdmin)).PostAsJsonAsync("api/Organizations/full", new
        {
            organization = new { nameAr = code, nameEn = code, code, timeZone = "Africa/Cairo", currency = "EGP" },
            branches = new[]
            {
                new { nameAr = code + "1", nameEn = code + "1", code = code + "-1", countryId, isHeadquarter = true },
                new { nameAr = code + "2", nameEn = code + "2", code = code + "-2", countryId, isHeadquarter = false }
            },
            adminUser = new { email = $"admin@{code}.test", fullName = "Admin " + code, password = TenantFixture.Password, userName = (string?)null },
            hrManagerUser = new { email = $"hr@{code}.test", fullName = "HR " + code, password = TenantFixture.Password, userName = (string?)null }
        });
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());

        var organizationId = await QueryAsync(shared, db =>
            db.Organizations.IgnoreQueryFilters().Where(o => o.Code == code).Select(o => o.Id).SingleAsync());

        (await QueryAsync(shared, db => db.OrganizationPayrollSettings.IgnoreQueryFilters()
                .CountAsync(s => s.TenantId == organizationId && !s.IsDeleted)))
            .Should().Be(1, "the organization gets its payroll settings");

        // D-02: its own copy of every request sub-type template.
        var templates = await QueryAsync(shared, db => db.VacationTypes.IgnoreQueryFilters()
            .Where(t => t.TenantId == Guid.Empty && !t.IsDeleted).Select(t => t.NameEn).OrderBy(n => n).ToListAsync());
        var own = await QueryAsync(shared, db => db.VacationTypes.IgnoreQueryFilters()
            .Where(t => t.TenantId == organizationId).Select(t => t.NameEn).OrderBy(n => n).ToListAsync());
        own.Should().Equal(templates).And.NotBeEmpty();
        (await QueryAsync(shared, db => db.AttendanceCorrectionTypes.IgnoreQueryFilters().CountAsync(t => t.TenantId == organizationId)))
            .Should().Be(await QueryAsync(shared, db => db.AttendanceCorrectionTypes.IgnoreQueryFilters().CountAsync(t => t.TenantId == Guid.Empty && !t.IsDeleted)));

        await AssertBranchDefaultsAsync(shared, organizationId, expectedBranches: 2);
    }

    [Fact]
    public async Task New_Branch_Starts_With_Attendance_And_Request_Settings()
    {
        var shared = await _sql.WorldAsync();
        var tenant = shared.World.B;
        var countryId = await QueryAsync(shared, db => db.Countries.IgnoreQueryFilters().Select(c => c.Id).FirstAsync());
        var code = "OB" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();

        var response = await (await shared.Api.AsAsync(tenant.OrgAdmin)).PostAsJsonAsync("api/Branches", new
        {
            nameAr = code, nameEn = code, code, countryId, timeZone = "Africa/Cairo", currency = "EGP", isHeadquarter = false
        });
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());

        var branchId = await QueryAsync(shared, db =>
            db.Branches.IgnoreQueryFilters().Where(b => b.Code == code).Select(b => b.Id).SingleAsync());

        var attendance = await QueryAsync(shared, db => db.BranchAttendanceSettings.IgnoreQueryFilters()
            .Where(s => s.BranchId == branchId && !s.IsDeleted).Select(s => s.TenantId).ToListAsync());
        attendance.Should().Equal(new[] { tenant.OrganizationId }, "one attendance setting in the branch's organization");

        // D-11: a new branch can take attendance from day one: Location (and Manual for HR), no FaceId.
        var methods = await QueryAsync(shared, db => db.BranchAttendanceSettings.IgnoreQueryFilters()
            .SingleAsync(s => s.BranchId == branchId && !s.IsDeleted));
        methods.AllowLocation.Should().BeTrue();
        methods.AllowManual.Should().BeTrue();
        methods.AllowFaceId.Should().BeFalse();
        methods.AllowFingerprint.Should().BeFalse();
        methods.PrimaryMethod.Should().Be(AttendanceMethod.Location);

        var activeTypes = await ActiveRequestTypeCountAsync(shared);
        var requestTenants = await QueryAsync(shared, db => db.BranchRequestSettings.IgnoreQueryFilters()
            .Where(s => s.BranchId == branchId && !s.IsDeleted).Select(s => s.TenantId).ToListAsync());
        requestTenants.Should().HaveCount(activeTypes).And.OnlyContain(t => t == tenant.OrganizationId);
    }

    /// <summary>
    /// The super admin's form sends an empty commercial registration number when it is left blank.
    /// The number is unique among organizations, so an empty one must be stored as "none" (null):
    /// otherwise only the first company created without it succeeds and the next one fails with 500.
    /// </summary>
    [Fact]
    public async Task Two_Organizations_Without_Commercial_Registration_Number_Can_Be_Created()
    {
        var shared = await _sql.WorldAsync();
        var countryId = await QueryAsync(shared, db => db.Countries.IgnoreQueryFilters().Select(c => c.Id).FirstAsync());
        var admin = await shared.Api.AsAsync(shared.World.SuperAdmin);

        for (var i = 0; i < 2; i++)
        {
            var code = "CR" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
            var response = await admin.PostAsJsonAsync("api/Organizations/full", new
            {
                organization = new
                {
                    nameAr = code, nameEn = code, code, timeZone = "Africa/Cairo", currency = "EGP",
                    commercialRegistrationNumber = "", taxRegistrationNumber = ""
                },
                branches = new[] { new { nameAr = code, nameEn = code, code = code + "-1", countryId, isHeadquarter = true } },
                adminUser = new { email = $"admin@{code}.test", fullName = "Admin " + code, password = TenantFixture.Password, userName = (string?)null },
                hrManagerUser = new { email = $"hr@{code}.test", fullName = "HR " + code, password = TenantFixture.Password, userName = (string?)null }
            });
            response.IsSuccessStatusCode.Should().BeTrue($"organization {i + 1}: {await response.Content.ReadAsStringAsync()}");

            (await QueryAsync(shared, db => db.Organizations.IgnoreQueryFilters()
                    .Where(o => o.Code == code).Select(o => o.CommercialRegistrationNumber).SingleAsync()))
                .Should().BeNull("a blank number is no number");
        }
    }

    private static async Task AssertBranchDefaultsAsync(SharedWorld shared, Guid organizationId, int expectedBranches)
    {
        var branchIds = await QueryAsync(shared, db => db.Branches.IgnoreQueryFilters()
            .Where(b => b.OrganizationId == organizationId && !b.IsDeleted).Select(b => b.Id).ToListAsync());
        branchIds.Should().HaveCount(expectedBranches);

        var activeTypes = await ActiveRequestTypeCountAsync(shared);
        activeTypes.Should().BeGreaterThan(0);

        foreach (var branchId in branchIds)
        {
            (await QueryAsync(shared, db => db.BranchAttendanceSettings.IgnoreQueryFilters()
                    .CountAsync(s => s.BranchId == branchId && s.TenantId == organizationId && !s.IsDeleted)))
                .Should().Be(1, "every branch gets an attendance setting");

            (await QueryAsync(shared, db => db.BranchRequestSettings.IgnoreQueryFilters()
                    .CountAsync(s => s.BranchId == branchId && s.TenantId == organizationId && !s.IsDeleted)))
                .Should().Be(activeTypes, "every branch gets a request setting per active request type");
        }
    }

    private static Task<int> ActiveRequestTypeCountAsync(SharedWorld shared) =>
        QueryAsync(shared, db => db.RequestTypes.IgnoreQueryFilters().CountAsync(rt => rt.IsActive && !rt.IsDeleted));

    private static async Task<T> QueryAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> query)
    {
        using var scope = shared.Factory.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }
    /// <summary>
    /// D-11: a branch with the new defaults but no check-in point yet: the punch is refused with a code the
    /// apps recognise and a message that says what to do, not "out of range".
    /// </summary>
    [Fact]
    public async Task New_Branch_Without_CheckIn_Point_Refuses_Punch_With_Clear_Message()
    {
        var shared = await _sql.WorldAsync();
        var (_, user) = await TenantFixture.AddOrganizationWithUserAsync(shared.Factory);
        await QueryAsync(shared, async db =>
        {
            var branchId = await db.Employees.IgnoreQueryFilters().Where(e => e.Id == user.EmployeeId)
                .Select(e => e.BranchId!.Value).SingleAsync();
            var branch = await db.Branches.IgnoreQueryFilters().SingleAsync(b => b.Id == branchId);
            await OrganizationDefaults.AddForNewBranchesAsync(db, new[] { branch }, CancellationToken.None);
            await db.SaveChangesAsync();
            return 0;
        });

        var response = await (await shared.Api.AsAsync(user)).PostAsJsonAsync("api/Attendance/check",
            AttendanceTestData.LocationPunch(1));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("Attendance.NoCheckInPoints").And.Contain("HR");
    }
}
