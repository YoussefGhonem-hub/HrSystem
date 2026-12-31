using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Account;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Storage.AWS3.Models;
using Storage.AWS3.Services;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>
/// P4: EMP-09 (account-settings ids), EMP-10 (e-mail follows), EMP-11 (manager cycle), EMP-12/EMP-18 (role change),
/// EMP-13 (global e-mail), EMP-14 (one HR rule), DATA-17 (retry and storage).
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class EmployeeAccountAndRolesTests
{
    private readonly SqlServerFixture _sql;

    public EmployeeAccountAndRolesTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task AccountSettings_Each_Route_Means_One_Id()
    {
        var shared = await _sql.WorldAsync();
        var user = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        var byUser = await hr.GetAsync($"api/Users/{user.UserId}/account-settings");
        byUser.StatusCode.Should().Be(HttpStatusCode.OK, await byUser.Content.ReadAsStringAsync());
        (await DataAsync(byUser)).GetProperty("id").GetGuid().Should().Be(user.UserId);

        var byEmployee = await hr.GetAsync($"api/Employees/{user.EmployeeId}/account-settings");
        byEmployee.StatusCode.Should().Be(HttpStatusCode.OK, await byEmployee.Content.ReadAsStringAsync());
        (await DataAsync(byEmployee)).GetProperty("id").GetGuid().Should().Be(user.UserId);

        (await hr.GetAsync($"api/Users/{user.EmployeeId}/account-settings")).StatusCode
            .Should().Be(HttpStatusCode.NotFound, "EMP-09: Users/{id} takes a user id only");

        var me = await (await shared.Api.AsAsync(user)).GetAsync("api/Users/me/account-settings");
        me.StatusCode.Should().Be(HttpStatusCode.OK, await me.Content.ReadAsStringAsync());
        (await DataAsync(me)).GetProperty("id").GetGuid().Should().Be(user.UserId);

        (await (await shared.Api.AsAsync(user)).GetAsync($"api/Employees/{user.EmployeeId}/account-settings"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Employee_Email_Change_Moves_Login_And_Account_Email()
    {
        var shared = await _sql.WorldAsync();
        var user = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var newEmail = $"moved.{Guid.NewGuid():N}@test.local";

        var response = await hr.PutAsJsonAsync($"api/Employees/{user.EmployeeId}/personal-info",
            await PersonalInfoAsync(shared, user.EmployeeId!.Value, newEmail));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var account = await WithDbAsync(shared, db => db.Users.AsNoTracking().SingleAsync(u => u.Id == user.UserId));
        account.Email.Should().Be(newEmail, "EMP-10");
        account.NormalizedEmail.Should().Be(newEmail.ToUpperInvariant());
        (await shared.Api.LoginAsync(newEmail, user.Password)).StatusCode.Should().Be(HttpStatusCode.OK,
            "the user name was the e-mail, so it follows");
        (await shared.Api.LoginAsync(user.Username, user.Password)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Personal_Info_Save_Without_Email_Change_Keeps_Login()
    {
        var shared = await _sql.WorldAsync();
        var user = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var currentEmail = await WithDbAsync(shared, db => db.Employees.IgnoreQueryFilters()
            .Where(e => e.Id == user.EmployeeId).Select(e => e.Email).SingleAsync());

        var response = await hr.PutAsJsonAsync($"api/Employees/{user.EmployeeId}/personal-info",
            await PersonalInfoAsync(shared, user.EmployeeId!.Value, currentEmail));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        (await shared.Api.LoginAsync(user.Username, user.Password)).StatusCode.Should().Be(HttpStatusCode.OK,
            "EMP-10: only an e-mail change moves the account");
    }

    [Fact]
    public async Task Employee_Email_Taken_By_Another_Organization_Account_Returns_409()
    {
        var shared = await _sql.WorldAsync();
        var user = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var other = shared.World.B.User(RoleNames.Employee);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        var response = await hr.PutAsJsonAsync($"api/Employees/{user.EmployeeId}/personal-info",
            await PersonalInfoAsync(shared, user.EmployeeId!.Value, other.Username));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict, await response.Content.ReadAsStringAsync());
        (await WithDbAsync(shared, db => db.Employees.IgnoreQueryFilters().AsNoTracking().SingleAsync(e => e.Id == user.EmployeeId)))
            .Email.Should().NotBe(other.Username);
    }

    [Fact]
    public async Task Duplicate_Email_Across_Tenants_Returns_409()
    {
        var shared = await _sql.WorldAsync();
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var fields = await EmployeeCreateAndUserTests.WizardFieldsAsync(shared);
        fields["PersonalInfo.Email"] = shared.World.B.User(RoleNames.Employee).Username;
        shared.Factory.Errors.Drain(); // only this request's errors count

        var response = await hr.PostAsync("api/Employees/full", EmployeeCreateAndUserTests.Form(fields));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict, await response.Content.ReadAsStringAsync());
        shared.Factory.Errors.Drain().Should().BeEmpty("EMP-13: a clean 409, not an exception");
    }

    [Fact]
    public async Task Direct_Manager_Cycle_Rejected()
    {
        var shared = await _sql.WorldAsync();
        var a = await TenantFixture.AddEmployeeWithoutAccountAsync(shared.Factory, shared.World.A);
        var b = await TenantFixture.AddEmployeeWithoutAccountAsync(shared.Factory, shared.World.A);
        var c = await TenantFixture.AddEmployeeWithoutAccountAsync(shared.Factory, shared.World.A);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        (await hr.PostAsJsonAsync("api/Employees/direct-manager", new { employeeId = a.EmployeeId, directManagerId = b.EmployeeId }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await hr.PostAsJsonAsync("api/Employees/direct-manager", new { employeeId = b.EmployeeId, directManagerId = c.EmployeeId }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var loop = await hr.PostAsJsonAsync("api/Employees/direct-manager", new { employeeId = c.EmployeeId, directManagerId = a.EmployeeId });
        loop.StatusCode.Should().Be(HttpStatusCode.BadRequest, "EMP-11: A→B→C→A");

        var jobInfo = await hr.PutAsJsonAsync($"api/Employees/{c.EmployeeId}/job-info", JobInfo(c, a.EmployeeId, null));
        jobInfo.StatusCode.Should().Be(HttpStatusCode.BadRequest, await jobInfo.Content.ReadAsStringAsync());

        (await WithDbAsync(shared, db => db.Employees.IgnoreQueryFilters().AsNoTracking().SingleAsync(e => e.Id == c.EmployeeId)))
            .DirectManagerId.Should().BeNull();
    }

    [Theory]
    [InlineData("job-info")]
    [InlineData("roles")]
    public async Task Demote_Removes_All_Branch_Roles_Next_Jwt_Clean(string path)
    {
        var shared = await _sql.WorldAsync();
        var (user, structure) = await HrManagerWithJobAsync(shared);
        await WithDbAsync(shared, async db =>
        {
            db.UserBranchRoles.Add(new UserBranchRole
            {
                Id = Guid.NewGuid(), UserId = user.UserId, BranchId = shared.World.A.Branch2.Id, RoleName = RoleNames.HRManager,
                TenantId = shared.World.A.OrganizationId
            });
            return await db.SaveChangesAsync();
        });
        var oa = await shared.Api.AsAsync(shared.World.A.OrgAdmin);
        var employeeRoleId = await RoleIdAsync(shared, RoleNames.Employee);

        var response = path == "job-info"
            ? await oa.PutAsJsonAsync($"api/Employees/{user.EmployeeId}/job-info", JobInfo(structure, null, employeeRoleId))
            : await oa.PutAsJsonAsync($"api/Employees/{user.EmployeeId}/roles", new { employeeId = user.EmployeeId, roleIds = new[] { employeeRoleId } });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var rows = await WithDbAsync(shared, db => db.UserBranchRoles.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.UserId == user.UserId && !r.IsDeleted).ToListAsync());
        rows.Should().ContainSingle("EMP-18: the old role in branch 2 goes too");
        rows[0].RoleName.Should().Be(RoleNames.Employee);
        rows[0].BranchId.Should().Be(structure.BranchId);

        var login = await shared.Api.LoginAsync(user.Username, user.Password);
        var roles = (await DataAsync(login)).GetProperty("roles").EnumerateArray().Select(r => r.GetString()).ToList();
        roles.Should().Equal(RoleNames.Employee);
    }

    [Fact]
    public async Task HRSpecialist_Can_List_Employee_Documents()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddEmployeeWithoutAccountAsync(shared.Factory, shared.World.A);
        var hrs = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRSpecialist));

        var response = await hrs.GetAsync($"api/Employees/{employee.EmployeeId}/documents");

        response.StatusCode.Should().Be(HttpStatusCode.OK, "EMP-14: HRSpecialist is HR staff in every handler");
    }

    [Fact]
    public async Task CreateEmployeeFull_Transient_Failure_No_Duplicate_No_Orphan_S3()
    {
        var shared = await _sql.WorldAsync();
        var storage = new FakeStorage();
        var failOnce = new FailOnceInterceptor("EmployeeLeaveBalances");
        await using var factory = shared.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
            services.RemoveAll<DbContextOptions>();
            services.AddDbContext<ApplicationDbContext>(o => o
                .UseSqlServer(shared.Factory.ConnectionString, sql => sql.EnableRetryOnFailure(3, TimeSpan.FromMilliseconds(200), null))
                .AddInterceptors(failOnce));
            services.RemoveAll<IStorageService>();
            services.AddSingleton<IStorageService>(storage);
        }));
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", await shared.Api.TokenAsync(shared.World.A.User(RoleNames.HRManager)));

        var fields = await EmployeeCreateAndUserTests.WizardFieldsAsync(shared);
        var form = EmployeeCreateAndUserTests.Form(fields);
        form.Add(new StringContent(((int)HrSystem.Domain.Enums.EmployeeDocumentType.CV).ToString()), "Documents.Types[0].DocumentType");
        var file = new ByteArrayContent("%PDF-1.4 cv"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(file, "Documents.Types[0].Attachments", "cv.pdf");
        failOnce.Armed = true;

        var response = await client.PostAsync("api/Employees/full", form);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        failOnce.Failures.Should().Be(1, "the first attempt failed after the upload");
        var email = fields["PersonalInfo.Email"];
        var employees = await WithDbAsync(shared, db => db.Employees.IgnoreQueryFilters().AsNoTracking()
            .Where(e => e.Email == email).Select(e => e.Id).ToListAsync());
        employees.Should().ContainSingle("DATA-17: the retry starts clean, no duplicate");
        var documents = await WithDbAsync(shared, db => db.EmployeeDocuments.IgnoreQueryFilters().AsNoTracking()
            .Where(d => d.EmployeeId == employees[0]).Select(d => d.FilePath).ToListAsync());
        documents.Should().ContainSingle();

        storage.Uploaded.Should().HaveCount(2);
        storage.Deleted.Should().ContainSingle().Which.Should().Be(storage.Uploaded[0], "the failed attempt's file is removed");
        documents[0].Should().Be(storage.Uploaded[1]);
    }

    [Fact]
    public async Task CreateEmployeeFull_Failure_After_Upload_Removes_File()
    {
        var shared = await _sql.WorldAsync();
        var storage = new FakeStorage();
        var fail = new FailOnceInterceptor("EmployeeLeaveBalances", transient: false);
        await using var factory = shared.Factory.WithWebHostBuilder(b => b.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
            services.RemoveAll<DbContextOptions>();
            services.AddDbContext<ApplicationDbContext>(o => o
                .UseSqlServer(shared.Factory.ConnectionString, sql => sql.EnableRetryOnFailure(3, TimeSpan.FromMilliseconds(200), null))
                .AddInterceptors(fail));
            services.RemoveAll<IStorageService>();
            services.AddSingleton<IStorageService>(storage);
        }));
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", await shared.Api.TokenAsync(shared.World.A.User(RoleNames.HRManager)));
        var fields = await EmployeeCreateAndUserTests.WizardFieldsAsync(shared);
        var form = EmployeeCreateAndUserTests.Form(fields);
        form.Add(new StringContent(((int)HrSystem.Domain.Enums.EmployeeDocumentType.CV).ToString()), "Documents.Types[0].DocumentType");
        form.Add(new ByteArrayContent("%PDF-1.4 cv"u8.ToArray()), "Documents.Types[0].Attachments", "cv.pdf");
        fail.Armed = true;

        var response = await client.PostAsync("api/Employees/full", form);

        response.IsSuccessStatusCode.Should().BeFalse();
        storage.Uploaded.Should().ContainSingle();
        storage.Deleted.Should().BeEquivalentTo(storage.Uploaded, "DATA-17: no orphan file when the create rolls back");
        var email = fields["PersonalInfo.Email"];
        (await WithDbAsync(shared, db => db.Employees.IgnoreQueryFilters().AnyAsync(e => e.Email == email))).Should().BeFalse();
    }

    private sealed class FakeStorage : IStorageService
    {
        public List<string> Uploaded { get; } = new();
        public List<string> Deleted { get; } = new();

        public Task<StoredFile> Upload(IFormFile? file, CancellationToken cancellationToken = default)
        {
            var key = $"test/{Guid.NewGuid():N}";
            lock (Uploaded) Uploaded.Add(key);
            return Task.FromResult(new StoredFile { Key = key, FileName = file?.FileName, FileSize = file?.Length });
        }

        public async Task<List<StoredFile>?> UploadFiles(List<IFormFile>? file, CancellationToken cancellationToken = default)
        {
            var result = new List<StoredFile>();
            foreach (var f in file ?? []) result.Add(await Upload(f, cancellationToken));
            return result;
        }

        public Task<bool> Delete(string key, CancellationToken cancellationToken = default)
        {
            lock (Deleted) Deleted.Add(key);
            return Task.FromResult(true);
        }

        public Task<DownloadedFile> DownloadFile(string key, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<string?> DownloadFileUrl(string? key, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>($"https://storage.test/{key}");
    }

    /// <summary>Throws once: a transient error (TimeoutException, retried by the SQL Server strategy) or a fatal one.</summary>
    private sealed class FailOnceInterceptor : DbCommandInterceptor
    {
        private readonly string _table;
        private readonly bool _transient;
        public FailOnceInterceptor(string table, bool transient = true)
        {
            _table = table;
            _transient = transient;
        }
        public volatile bool Armed;
        public int Failures;

        private void Maybe(DbCommand command)
        {
            if (Armed && command.CommandText.Contains(_table, StringComparison.Ordinal)
                && (command.CommandText.Contains("INSERT", StringComparison.Ordinal) || command.CommandText.Contains("MERGE", StringComparison.Ordinal)))
            {
                Armed = false;
                Interlocked.Increment(ref Failures);
                throw _transient
                    ? new TimeoutException("simulated transient failure")
                    : new InvalidOperationException("simulated failure");
            }
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Maybe(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Maybe(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private static async Task<(TestUser User, TenantFixture.AccountlessEmployee Structure)> HrManagerWithJobAsync(SharedWorld shared)
    {
        var user = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.HRManager);
        var structure = await TenantFixture.AddEmployeeWithoutAccountAsync(shared.Factory, shared.World.A);
        await WithDbAsync(shared, async db =>
        {
            var e = await db.Employees.IgnoreQueryFilters().SingleAsync(x => x.Id == user.EmployeeId);
            e.DepartmentId = structure.DepartmentId;
            e.JobTitleId = structure.JobTitleId;
            return await db.SaveChangesAsync();
        });
        return (user, structure with { EmployeeId = user.EmployeeId!.Value });
    }

    private static object JobInfo(TenantFixture.AccountlessEmployee e, Guid? managerId, Guid? roleId) => new
    {
        employeeId = e.EmployeeId,
        departmentId = e.DepartmentId,
        jobTitleId = e.JobTitleId,
        directManagerId = managerId,
        branchId = e.BranchId,
        contractTypeId = ContractTypeIds.Permanent,
        hiringDate = new DateTime(2024, 1, 1),
        probationPeriodMonths = 0,
        roleId
    };

    private static Task<object> PersonalInfoAsync(SharedWorld shared, Guid employeeId, string email) => WithDbAsync<object>(shared, async db =>
    {
        var e = await db.Employees.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == employeeId);
        return new
        {
            employeeId,
            firstNameAr = e.FirstNameAr, lastNameAr = e.LastNameAr, firstNameEn = e.FirstNameEn, lastNameEn = e.LastNameEn,
            nationalId = e.NationalId, dateOfBirth = e.DateOfBirth, genderId = e.GenderId, maritalStatusId = e.MaritalStatusId,
            email, phoneNumber = string.IsNullOrEmpty(e.PhoneNumber) ? "01000000000" : e.PhoneNumber,
            addressAr = string.IsNullOrEmpty(e.AddressAr) ? "-" : e.AddressAr
        };
    });

    private static Task<Guid> RoleIdAsync(SharedWorld shared, string role) =>
        WithDbAsync(shared, db => db.Roles.Where(r => r.Name == role).Select(r => r.Id).SingleAsync());

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("data").Clone();
    }

    private static async Task<T> WithDbAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> work)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try
        {
            return await work(db);
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }
}
