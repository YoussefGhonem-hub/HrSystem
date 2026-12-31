using HrSystem.Domain.Entities.Account;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using EmployeeEntity = HrSystem.Domain.Entities.Employee.Employee;

namespace HrSystem.IntegrationTests.Infrastructure;

/// <summary>
/// Builds the <see cref="TenantWorld"/> directly in the database, the way an onboarded company looks:
/// organization, branches, employees, Identity users with roles, and UserBranchRoles.
/// Users then log in through the real /api/Auth/login, so tokens come from the production code path.
/// </summary>
public static class TenantFixture
{
    public const string Password = "Test-Passw0rd!";

    private static readonly Guid ActiveStatusId = Guid.Parse("00000000-0000-0000-0008-000000000001");

    private static readonly string[] BranchRoles =
    [
        RoleNames.HRManager,
        RoleNames.HRSpecialist,
        RoleNames.DepartmentManager,
        RoleNames.Employee,
        RoleNames.Employee // coworker
    ];

    public static async Task<TenantWorld> BuildAsync(HrApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<ApplicationDbContext>();
        var users = services.GetRequiredService<UserManager<ApplicationUser>>();
        var roles = services.GetRequiredService<RoleManager<ApplicationRole>>();
        var env = services.GetRequiredService<IWebHostEnvironment>();

        // Same flag Program.cs sets around seeding: the fixture writes for two tenants at once.
        CurrentUser.BypassScopeFilters = true;
        try
        {
            var countryId = await db.Countries.IgnoreQueryFilters().Select(c => c.Id).FirstAsync();

            var orgA = await CreateOrganizationAsync(db, "A", countryId);
            var orgB = await CreateOrganizationAsync(db, "B", countryId);

            // Lookups that hang off the first organization (MT-03) appear on the next startup in production.
            // Rerun the same insert-only reference seed so the world matches a restarted server.
            await AppDbContextSeed.SeedReferenceDataAsync(db, roles, Path.Combine(env.WebRootPath, "SeedData"));

            var genderId = await db.Genders.IgnoreQueryFilters().Select(g => g.Id).FirstAsync();
            var maritalId = await db.MaritalStatuses.IgnoreQueryFilters().Select(m => m.Id).FirstAsync();

            var counter = 0;
            var tenantA = await CreateUsersAsync(db, users, "A", orgA, genderId, maritalId, () => ++counter);
            var tenantB = await CreateUsersAsync(db, users, "B", orgB, genderId, maritalId, () => ++counter);

            var superAdmin = await CreateUserAsync(
                db, users, RoleNames.SuperAdmin, "superadmin@test.local", orgA.Org.Id, branchId: null, employee: null);

            return new TenantWorld(tenantA, tenantB, superAdmin);
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }

    private static int _extraCounter = 9000;

    /// <summary>
    /// Adds a new employee with an account to a tenant of the shared world, for tests that change a user
    /// (roles, password, status). Fixture users are never changed; tests use one of these instead.
    /// </summary>
    public static async Task<TestUser> AddUserAsync(HrApiFactory factory, TestTenant tenant, string role, int branch = 1)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<ApplicationDbContext>();
        var users = services.GetRequiredService<UserManager<ApplicationUser>>();

        CurrentUser.BypassScopeFilters = true;
        try
        {
            var genderId = await db.Genders.IgnoreQueryFilters().Select(g => g.Id).FirstAsync();
            var maritalId = await db.MaritalStatuses.IgnoreQueryFilters().Select(m => m.Id).FirstAsync();
            var n = Interlocked.Increment(ref _extraCounter);
            var branchId = tenant.Branches[branch - 1].Id;
            var employee = NewEmployee(tenant.OrganizationId, branchId, genderId, maritalId, n, $"Extra{role}", tenant.Key);
            var username = $"extra{n}.{role.ToLowerInvariant()}.{tenant.Key.ToLowerInvariant()}@test.local";
            return await CreateUserAsync(db, users, role, username, tenant.OrganizationId, branchId, employee);
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }

    /// <summary>
    /// A separate organization (one branch, one Employee user) that a test may change freely: deactivate,
    /// expire its trial or subscription, delete (P4 login tests). <paramref name="configure"/> runs before save.
    /// </summary>
    public static async Task<(Guid OrganizationId, TestUser User)> AddOrganizationWithUserAsync(
        HrApiFactory factory, Action<Organization>? configure = null, string role = RoleNames.Employee)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<ApplicationDbContext>();
        var users = services.GetRequiredService<UserManager<ApplicationUser>>();

        CurrentUser.BypassScopeFilters = true;
        try
        {
            var n = Interlocked.Increment(ref _extraCounter);
            var countryId = await db.Countries.IgnoreQueryFilters().Select(c => c.Id).FirstAsync();
            var genderId = await db.Genders.IgnoreQueryFilters().Select(g => g.Id).FirstAsync();
            var maritalId = await db.MaritalStatuses.IgnoreQueryFilters().Select(m => m.Id).FirstAsync();

            var org = new Organization
            {
                NameEn = $"Extra Org {n}", NameAr = $"Extra Org {n}", Code = $"XO{n}",
                Email = $"xo{n}@test.local", SubscriptionStartDate = DateTime.UtcNow.Date,
                IsActive = true, MaxEmployees = 50
            };
            org.TenantId = org.Id;
            var branch = new Branch
            {
                NameEn = $"Extra Org {n} HQ", NameAr = $"Extra Org {n} HQ", Code = $"XO{n}-01",
                OrganizationId = org.Id, TenantId = org.Id, CountryId = countryId,
                TimeZone = "Egypt Standard Time", IsHeadquarter = true, IsActive = true
            };
            branch.BranchId = branch.Id;
            configure?.Invoke(org);
            db.Organizations.Add(org);
            db.Branches.Add(branch);
            await db.SaveChangesAsync();

            var employee = NewEmployee(org.Id, branch.Id, genderId, maritalId, n, "XoEmployee", $"XO{n}");
            var user = await CreateUserAsync(db, users, role, $"xo{n}.{role.ToLowerInvariant()}@test.local", org.Id, branch.Id, employee);
            return (org.Id, user);
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }

    /// <summary>Plain employees (no accounts) in a branch of an extra organization; returns (Id, EmployeeCode).</summary>
    public static async Task<List<(Guid Id, string Code)>> AddEmployeesToBranchAsync(
        HrApiFactory factory, Guid orgId, Guid branchId, int count)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        CurrentUser.BypassScopeFilters = true;
        try
        {
            var genderId = await db.Genders.IgnoreQueryFilters().Select(g => g.Id).FirstAsync();
            var maritalId = await db.MaritalStatuses.IgnoreQueryFilters().Select(m => m.Id).FirstAsync();
            var created = new List<EmployeeEntity>();
            for (var i = 0; i < count; i++)
            {
                var n = Interlocked.Increment(ref _extraCounter);
                var employee = NewEmployee(orgId, branchId, genderId, maritalId, n, "BranchEmployee", "BE");
                db.Employees.Add(employee);
                created.Add(employee);
            }
            await db.SaveChangesAsync();
            return created.Select(e => (e.Id, e.EmployeeCode)).ToList();
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }

    /// <summary>An employee with no account yet, with a department and job title of its own (P1 account-creation tests).</summary>
    public sealed record AccountlessEmployee(Guid EmployeeId, Guid DepartmentId, Guid JobTitleId, Guid BranchId, string NationalId);

    public static async Task<AccountlessEmployee> AddEmployeeWithoutAccountAsync(HrApiFactory factory, TestTenant tenant, int branch = 1)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        CurrentUser.BypassScopeFilters = true;
        try
        {
            var genderId = await db.Genders.IgnoreQueryFilters().Select(g => g.Id).FirstAsync();
            var maritalId = await db.MaritalStatuses.IgnoreQueryFilters().Select(m => m.Id).FirstAsync();
            var n = Interlocked.Increment(ref _extraCounter);
            var branchId = tenant.Branches[branch - 1].Id;

            var department = new HrSystem.Domain.Entities.Employee.Department
            {
                Id = Guid.NewGuid(), TenantId = tenant.OrganizationId,
                BranchId = branchId, NameEn = $"Dept {n}", NameAr = $"Dept {n}", Code = $"D{n}"
            };
            var jobTitle = new HrSystem.Domain.Entities.Employee.JobTitle
            {
                Id = Guid.NewGuid(), TenantId = tenant.OrganizationId,
                BranchId = branchId, TitleEn = $"Title {n}", TitleAr = $"Title {n}", Code = $"J{n}"
            };
            db.Departments.Add(department);
            db.JobTitles.Add(jobTitle);

            var employee = NewEmployee(tenant.OrganizationId, branchId, genderId, maritalId, n, "Accountless", tenant.Key);
            employee.DepartmentId = department.Id;
            employee.JobTitleId = jobTitle.Id;
            db.Employees.Add(employee);
            await db.SaveChangesAsync();

            return new AccountlessEmployee(employee.Id, department.Id, jobTitle.Id, branchId, employee.NationalId);
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }

    private sealed record CreatedOrg(Organization Org, Branch[] Branches);

    private static async Task<CreatedOrg> CreateOrganizationAsync(ApplicationDbContext db, string key, Guid countryId)
    {
        var org = new Organization
        {
            NameEn = $"Tenant {key}",
            NameAr = $"شركة {key}",
            Code = $"T{key}",
            Email = $"org{key.ToLowerInvariant()}@test.local",
            SubscriptionStartDate = DateTime.UtcNow.Date,
            IsActive = true,
            MaxEmployees = 500
        };
        org.TenantId = org.Id;

        var branches = Enumerable.Range(1, 2)
            .Select(i => new Branch
            {
                NameEn = $"Tenant {key} Branch {i}",
                NameAr = $"فرع {i} {key}",
                Code = $"T{key}-0{i}",
                OrganizationId = org.Id,
                TenantId = org.Id,
                CountryId = countryId,
                TimeZone = "Egypt Standard Time",
                IsHeadquarter = i == 1,
                IsActive = true
            })
            .ToArray();

        foreach (var b in branches)
        {
            b.BranchId = b.Id;
        }

        db.Organizations.Add(org);
        db.Branches.AddRange(branches);
        await db.SaveChangesAsync();
        return new CreatedOrg(org, branches);
    }

    private static async Task<TestTenant> CreateUsersAsync(
        ApplicationDbContext db,
        UserManager<ApplicationUser> users,
        string key,
        CreatedOrg org,
        Guid genderId,
        Guid maritalId,
        Func<int> next)
    {
        var created = new List<TestUser>();
        var k = key.ToLowerInvariant();

        // OrganizationAdmin: tenant-wide, attached to the headquarters branch like the onboarding flow.
        var hq = org.Branches[0];
        var oaEmployee = NewEmployee(org.Org.Id, hq.Id, genderId, maritalId, next(), "OrgAdmin", key);
        created.Add(await CreateUserAsync(db, users, RoleNames.OrganizationAdmin, $"oa.{k}@test.local", org.Org.Id, hq.Id, oaEmployee));

        for (var b = 0; b < org.Branches.Length; b++)
        {
            var branch = org.Branches[b];
            var employeeIndex = 0;
            foreach (var role in BranchRoles)
            {
                var suffix = role == RoleNames.Employee ? $"{role}{++employeeIndex}" : role;
                var employee = NewEmployee(org.Org.Id, branch.Id, genderId, maritalId, next(), suffix, key);
                var username = $"{suffix.ToLowerInvariant()}.{k}{b + 1}@test.local";
                created.Add(await CreateUserAsync(db, users, role, username, org.Org.Id, branch.Id, employee));
            }
        }

        return new TestTenant(
            key,
            org.Org.Id,
            org.Branches.Select(br => new TestBranch(br.Id, br.Code, br.IsHeadquarter)).ToList(),
            created);
    }

    private static EmployeeEntity NewEmployee(
        Guid orgId, Guid branchId, Guid genderId, Guid maritalId, int n, string label, string tenantKey) => new()
    {
        TenantId = orgId,
        BranchId = branchId,
        EmployeeCode = $"T{tenantKey}-{n:D4}",
        FirstNameEn = label,
        LastNameEn = $"T{tenantKey}",
        FirstNameAr = label,
        LastNameAr = $"T{tenantKey}",
        NationalId = $"TEST{n:D10}",
        DateOfBirth = new DateTime(1990, 1, 1),
        GenderId = genderId,
        MaritalStatusId = maritalId,
        Email = $"{label.ToLowerInvariant()}.{n}@test.local",
        PhoneNumber = $"0100000{n:D4}",
        AddressAr = "-",
        StatusId = ActiveStatusId,
        HiringDate = new DateTime(2024, 1, 1)
    };

    private static async Task<TestUser> CreateUserAsync(
        ApplicationDbContext db,
        UserManager<ApplicationUser> users,
        string role,
        string username,
        Guid orgId,
        Guid? branchId,
        EmployeeEntity? employee)
    {
        if (employee is not null)
        {
            db.Employees.Add(employee);
            await db.SaveChangesAsync();
        }

        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = username,
            Email = username,
            EmailConfirmed = true,
            FullName = $"{role} {username}",
            IsActive = true,
            OrganizationId = orgId,
            EmployeeId = employee?.Id,
            BranchId = branchId
        };

        var result = await users.CreateAsync(user, Password);
        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"Fixture could not create {username}: {string.Join(", ", result.Errors.Select(e => e.Description))}");
        }

        await users.AddToRoleAsync(user, role);

        if (employee is not null)
        {
            employee.UserId = user.Id;
        }

        if (branchId.HasValue && RoleNames.RequiresBranchScope(role))
        {
            db.UserBranchRoles.Add(new UserBranchRole
            {
                UserId = user.Id,
                RoleName = role,
                TenantId = orgId,
                BranchId = branchId.Value
            });
        }

        await db.SaveChangesAsync();
        return new TestUser(role, username, Password, user.Id, employee?.Id, orgId, branchId);
    }
}
