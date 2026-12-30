using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using FluentAssertions;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>
/// P1 role gates over HTTP, with real tokens from /api/Auth/login. Authorization runs before model binding,
/// so the forbidden calls send an empty body and change nothing.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class RoleGateTests
{
    private readonly SqlServerFixture _sql;

    public RoleGateTests(SqlServerFixture sql) => _sql = sql;

    private static HttpRequestMessage Request(string method, string url) =>
        new(new HttpMethod(method), url)
        {
            // Upload actions only match multipart requests ([Consumes]); anything else is 415 before authorization.
            Content = url.EndsWith("/template", StringComparison.Ordinal)
                ? new MultipartFormDataContent()
                : JsonContent.Create(new { })
        };

    /// <summary>Employee calls on their own record or company-wide payroll that the matrix forbids.</summary>
    public static TheoryData<string, string, string> EmployeeForbidden => new()
    {
        // SEC-05: own salary and payroll configuration (3 endpoints).
        { "Employee_Cannot_Configure_Own_Salary", "PUT", "api/Employees/{self}/payroll" },
        { "Employee_Cannot_Configure_Own_Salary", "POST", "api/Employees/{self}/salaries" },
        { "Employee_Cannot_Configure_Own_Salary", "POST", "api/Payroll/employees/{self}/configuration" },
        // SEC-06: own leave balance (2 endpoints).
        { "Employee_Cannot_Upsert_Own_LeaveBalance", "PUT", "api/Employees/{self}/leave-balances" },
        { "Employee_Cannot_Upsert_Own_LeaveBalance", "POST", "api/LeaveBalances/{self}" },
        // SEC-07: payroll operations.
        { "Employee_Cannot_MarkAsPaid", "POST", "api/Payroll/mark-as-paid" },
        { "Employee_Cannot_Export_Bank_File", "GET", "api/Payroll/export-bank-file" },
        { "Employee_Cannot_Generate_Payslips", "POST", "api/Payroll/generate-payslips" },
        // SEC-24: bank template upload.
        { "Employee_Cannot_Upload_Bank_Template", "POST", $"api/Payroll/bank-export-profiles/{Guid.Empty}/template" },
        // SEC-08: status, direct manager and record edits are HR's.
        { "Employee_Cannot_Terminate_Coworker", "POST", "api/Employees/{coworker}/status-profile" },
        { "Employee_Cannot_Assign_Direct_Manager", "POST", "api/Employees/direct-manager" },
        { "Employee_Cannot_Update_Own_Record", "PUT", "api/Employees/{self}" },
        // SEC-04 / SEC-09: roles.
        { "Employee_Cannot_Change_Own_Roles", "PUT", "api/Employees/{self}/roles" },
        // SEC-23: document sync can delete HR's documents.
        { "Employee_Document_Sync_Cannot_Delete_HR_Documents", "PUT", "api/Employees/{self}/documents/sync" },
        // SEC-11: org structure writes.
        { "Employee_Cannot_Create_Department", "POST", "api/Departments" },
        { "Employee_Cannot_Create_Goal", "POST", "api/Goals" },
        // SEC-03: branches.
        { "Employee_Cannot_Delete_Branch", "DELETE", $"api/Branches/{Guid.Empty}" },
    };

    [Theory]
    [MemberData(nameof(EmployeeForbidden))]
    public async Task Employee_Forbidden_Call_Returns_403(string scenario, string method, string url)
    {
        var shared = await _sql.WorldAsync();
        var employee = shared.World.A.User(RoleNames.Employee);
        var coworker = shared.World.A.Coworker();
        var client = await shared.Api.AsAsync(employee);

        var response = await client.SendAsync(Request(method, url
            .Replace("{self}", employee.EmployeeId.ToString())
            .Replace("{coworker}", coworker.EmployeeId.ToString())));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, scenario);
    }

    [Theory]
    [InlineData("GET", "api/Employees/{employee}/salaries")]
    [InlineData("GET", "api/Payroll/payslips")]
    [InlineData("GET", "api/Payroll/overview?month=1&year=2026")]
    [InlineData("POST", "api/Payroll/employees/{employee}/configuration")]
    public async Task HRSpecialist_Cannot_Read_Or_Configure_Salaries_D08(string method, string url)
    {
        var shared = await _sql.WorldAsync();
        var client = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRSpecialist));
        var employee = shared.World.A.User(RoleNames.Employee);

        var response = await client.SendAsync(Request(method, url.Replace("{employee}", employee.EmployeeId.ToString())));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData(RoleNames.Employee)]
    [InlineData(RoleNames.DepartmentManager)]
    public async Task Employee_Can_Call_Me_ChangePassword(string role)
    {
        // SEC-19: me/* used to require an HR role, so employees and managers could not change their password.
        var shared = await _sql.WorldAsync();
        var client = await shared.Api.AsAsync(shared.World.A.User(role));

        (await client.GetAsync("api/Users/me/roles")).StatusCode.Should().Be(HttpStatusCode.OK);

        // A wrong current password: authorized, rejected by the handler, nothing changes.
        var change = await client.PostAsJsonAsync("api/Users/me/change-password", new
        {
            currentPassword = "not-the-password",
            newPassword = "N3w-Passw0rd!x",
            confirmPassword = "N3w-Passw0rd!x"
        });
        change.StatusCode.Should().NotBe(HttpStatusCode.Forbidden).And.NotBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("GET", "api/Branches")]
    [InlineData("POST", "api/Branches")]
    [InlineData("PUT", "api/Branches/{id}")]
    [InlineData("DELETE", "api/Branches/{id}")]
    [InlineData("GET", "api/RequestTypes/master")]
    [InlineData("GET", "api/Organizations/{org}/trial-status")]
    public async Task Anonymous_Call_Returns_401(string method, string url)
    {
        // SEC-03: these routes had [AllowAnonymous] or no [Authorize].
        var shared = await _sql.WorldAsync();
        var response = await shared.Api.Anonymous().SendAsync(Request(method, url
            .Replace("{id}", shared.World.A.Branch1.Id.ToString())
            .Replace("{org}", shared.World.A.OrganizationId.ToString())));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("GET", "api/Branches")]
    [InlineData("GET", "api/Users/me/roles")]
    [InlineData("GET", "api/Employees")]
    [InlineData("POST", "api/Branches")]
    public async Task Forged_Unsigned_Jwt_On_Any_Endpoint_Returns_401_And_Never_Sets_Tenant(string method, string url)
    {
        // SEC-02: an unsigned token claiming SuperAdmin of company B. It must be rejected, and nothing may
        // read its claims (CurrentUser used to fall back to the raw header).
        var shared = await _sql.WorldAsync();
        var forged = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer: "ContractingApi",
            audience: "ContractingApiUsers",
            claims:
            [
                new Claim("sub", shared.World.SuperAdmin.UserId.ToString()),
                new Claim("organization_id", shared.World.B.OrganizationId.ToString()),
                new Claim(ClaimTypes.Role, RoleNames.SuperAdmin)
            ],
            expires: DateTime.UtcNow.AddHours(1)));

        var client = shared.Api.Anonymous();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", forged);

        var response = await client.SendAsync(Request(method, url));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task HRManager_Passes_The_Gates_The_Employee_Is_Stopped_At()
    {
        // Control: the same calls are not role-blocked for HRManager (the handler may still answer 400/404).
        var shared = await _sql.WorldAsync();
        var employee = shared.World.A.User(RoleNames.Employee);
        var client = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        foreach (var (method, url) in new[]
                 {
                     ("GET", $"api/Employees/{employee.EmployeeId}/salaries"),
                     ("GET", "api/Payroll/payslips"),
                     ("GET", "api/Departments")
                 })
        {
            var response = await client.SendAsync(Request(method, url));
            response.StatusCode.Should().NotBe(HttpStatusCode.Forbidden, $"{method} {url}")
                .And.NotBe(HttpStatusCode.Unauthorized);
        }
    }
}
