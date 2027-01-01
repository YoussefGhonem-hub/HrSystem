using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Notifications;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Employees;

/// <summary>
/// D-20 (GAP-23): an employee uploads their own national ID, certificate or medical report; it waits for HR of
/// their branch and is part of the record only once approved. The employment contract (and the CV) stay HR's.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class DocumentSelfUploadTests
{
    private readonly SqlServerFixture _sql;

    public DocumentSelfUploadTests(SqlServerFixture sql) => _sql = sql;

    private static MultipartFormDataContent Form(EmployeeDocumentType type, string fileName = "id.pdf", string? name = null)
    {
        var form = new MultipartFormDataContent { { new StringContent(((int)type).ToString()), "DocumentType" } };
        if (name is not null) form.Add(new StringContent(name), "DocumentName");
        var file = new ByteArrayContent("%PDF-1.4 self upload"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(file, "File", fileName);
        return form;
    }

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(expected, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("data").Clone();
    }

    private static async Task<T> QueryAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> query)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        CurrentUser.BypassScopeFilters = true;
        try { return await query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()); }
        finally { CurrentUser.BypassScopeFilters = false; }
    }

    [Theory]
    [InlineData(EmployeeDocumentType.NationalId)]
    [InlineData(EmployeeDocumentType.Certificates)]
    [InlineData(EmployeeDocumentType.MedicalReport)]
    public async Task Employee_Uploads_Own_Document_It_Waits_For_Hr_Of_The_Branch(EmployeeDocumentType type)
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var employee = await shared.Api.AsAsync(owner);

        var uploaded = await DataAsync(await employee.PostAsync("api/Employees/me/documents", Form(type, name: "Mine")));
        var id = uploaded.GetProperty("id").GetGuid();
        uploaded.GetProperty("reviewStatus").GetInt32().Should().Be((int)DocumentReviewStatus.Pending);

        // The employee sees it, marked as waiting.
        var mine = await DataAsync(await employee.GetAsync("api/Employees/me/documents"));
        var item = mine.EnumerateArray().SelectMany(g => g.GetProperty("items").EnumerateArray()).Single(i => i.GetProperty("id").GetGuid() == id);
        item.GetProperty("reviewStatus").GetInt32().Should().Be((int)DocumentReviewStatus.Pending);

        // HR of the branch is told and finds it in the queue; HR of the other branch does not.
        var hr = shared.World.A.User(RoleNames.HRManager);
        (await QueryAsync(shared, db => db.Notifications.AnyAsync(n => n.UserId == hr.UserId && n.Type == NotificationTypes.DocumentSubmitted && n.EntityId == id)))
            .Should().BeTrue();
        var queue = await DataAsync(await (await shared.Api.AsAsync(hr)).GetAsync("api/Employees/documents/pending"));
        queue.EnumerateArray().Should().Contain(d => d.GetProperty("id").GetGuid() == id);
        var otherBranch = await DataAsync(await (await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager, branch: 2))).GetAsync("api/Employees/documents/pending"));
        otherBranch.EnumerateArray().Should().NotContain(d => d.GetProperty("id").GetGuid() == id);

        var row = await QueryAsync(shared, db => db.EmployeeDocuments.SingleAsync(d => d.Id == id));
        row.EmployeeId.Should().Be(owner.EmployeeId!.Value);
        row.ReviewStatus.Should().Be(DocumentReviewStatus.Pending);
    }

    [Theory]
    [InlineData(EmployeeDocumentType.EmploymentContract)]
    [InlineData(EmployeeDocumentType.CV)]
    [InlineData((EmployeeDocumentType)99)]
    public async Task Contract_CV_And_Unknown_Types_Are_Refused(EmployeeDocumentType type)
    {
        var shared = await _sql.WorldAsync();
        var employee = await shared.Api.AsAsync(await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee));

        var response = await employee.PostAsync("api/Employees/me/documents", Form(type));

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);
        body.Should().Contain("DocumentType");
    }

    [Fact]
    public async Task SuperAdmin_Has_No_Own_Documents_To_Upload()
    {
        var shared = await _sql.WorldAsync();
        var sa = await shared.Api.AsAsync(shared.World.SuperAdmin);
        (await sa.PostAsync("api/Employees/me/documents", Form(EmployeeDocumentType.NationalId))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Hr_Approves_Once_And_The_Employee_Is_Told()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var employee = await shared.Api.AsAsync(owner);
        var id = (await DataAsync(await employee.PostAsync("api/Employees/me/documents", Form(EmployeeDocumentType.Certificates)))).GetProperty("id").GetGuid();
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRSpecialist));

        var approved = await DataAsync(await hr.PostAsJsonAsync($"api/Employees/documents/{id}/review", new { approve = true }));
        approved.GetProperty("reviewStatus").GetInt32().Should().Be((int)DocumentReviewStatus.Approved);

        (await hr.PostAsJsonAsync($"api/Employees/documents/{id}/review", new { approve = false, note = "late" })).StatusCode
            .Should().Be(HttpStatusCode.Conflict, "a document is reviewed once");
        (await QueryAsync(shared, db => db.Notifications.AnyAsync(n => n.UserId == owner.UserId && n.Type == NotificationTypes.DocumentReviewed && n.EntityId == id)))
            .Should().BeTrue();

        // HR's view of the employee shows it approved.
        var details = await DataAsync(await hr.GetAsync($"api/Employees/{owner.EmployeeId}/details"));
        details.GetProperty("documents").EnumerateArray().SelectMany(g => g.GetProperty("attachments").EnumerateArray())
            .Single(a => a.GetProperty("id").GetGuid() == id).GetProperty("reviewStatus").GetInt32().Should().Be((int)DocumentReviewStatus.Approved);
        var queue = await DataAsync(await hr.GetAsync("api/Employees/documents/pending"));
        queue.EnumerateArray().Should().NotContain(d => d.GetProperty("id").GetGuid() == id);
    }

    [Fact]
    public async Task A_Rejection_Needs_A_Note_The_Employee_Sees()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var employee = await shared.Api.AsAsync(owner);
        var id = (await DataAsync(await employee.PostAsync("api/Employees/me/documents", Form(EmployeeDocumentType.MedicalReport)))).GetProperty("id").GetGuid();
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        (await hr.PostAsJsonAsync($"api/Employees/documents/{id}/review", new { approve = false })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await DataAsync(await hr.PostAsJsonAsync($"api/Employees/documents/{id}/review", new { approve = false, note = "The scan is not readable" }));

        var mine = await DataAsync(await employee.GetAsync("api/Employees/me/documents"));
        var item = mine.EnumerateArray().SelectMany(g => g.GetProperty("items").EnumerateArray()).Single(i => i.GetProperty("id").GetGuid() == id);
        item.GetProperty("reviewStatus").GetInt32().Should().Be((int)DocumentReviewStatus.Rejected);
        item.GetProperty("reviewNote").GetString().Should().Be("The scan is not readable");
    }

    [Fact]
    public async Task Only_Hr_Of_The_Branch_Reviews_And_Never_Their_Own()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var id = (await DataAsync(await (await shared.Api.AsAsync(owner)).PostAsync("api/Employees/me/documents", Form(EmployeeDocumentType.NationalId))))
            .GetProperty("id").GetGuid();

        var otherBranchHr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager, branch: 2));
        (await otherBranchHr.PostAsJsonAsync($"api/Employees/documents/{id}/review", new { approve = true })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var otherTenantHr = await shared.Api.AsAsync(shared.World.B.User(RoleNames.HRManager));
        (await otherTenantHr.PostAsJsonAsync($"api/Employees/documents/{id}/review", new { approve = true })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var manager = await shared.Api.AsAsync(shared.World.A.User(RoleNames.DepartmentManager));
        (await manager.PostAsJsonAsync($"api/Employees/documents/{id}/review", new { approve = true })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await manager.GetAsync("api/Employees/documents/pending")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await (await shared.Api.AsAsync(owner)).PostAsJsonAsync($"api/Employees/documents/{id}/review", new { approve = true })).StatusCode
            .Should().Be(HttpStatusCode.Forbidden, "employees do not review");

        // An HR specialist uploads their own document: HR colleagues review it, not them.
        var hrOwner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.HRSpecialist);
        var hrClient = await shared.Api.AsAsync(hrOwner);
        var own = (await DataAsync(await hrClient.PostAsync("api/Employees/me/documents", Form(EmployeeDocumentType.Certificates)))).GetProperty("id").GetGuid();
        (await hrClient.PostAsJsonAsync($"api/Employees/documents/{own}/review", new { approve = true })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await QueryAsync(shared, db => db.EmployeeDocuments.Where(d => d.Id == id || d.Id == own).Select(d => d.ReviewStatus).ToListAsync()))
            .Should().OnlyContain(s => s == DocumentReviewStatus.Pending);
    }

    [Fact]
    public async Task Documents_Hr_Uploads_Are_Approved_From_The_Start()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var form = Form(EmployeeDocumentType.EmploymentContract, "contract.pdf");
        form.Add(new StringContent(owner.EmployeeId!.Value.ToString()), "EmployeeId");

        var id = (await DataAsync(await hr.PostAsync($"api/Employees/{owner.EmployeeId}/documents", form))).GetProperty("id").GetGuid();

        (await QueryAsync(shared, db => db.EmployeeDocuments.Where(d => d.Id == id).Select(d => d.ReviewStatus).SingleAsync()))
            .Should().Be(DocumentReviewStatus.Approved);
    }

    [Fact]
    public async Task Hr_Sync_Never_Drops_A_Document_Waiting_For_Review()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var pending = (await DataAsync(await (await shared.Api.AsAsync(owner)).PostAsync("api/Employees/me/documents", Form(EmployeeDocumentType.NationalId))))
            .GetProperty("id").GetGuid();
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        // HR saves the documents tab from a page opened before the upload: the new document is not in the list.
        using var form = new MultipartFormDataContent { { new StringContent(owner.EmployeeId!.Value.ToString()), "EmployeeId" } };
        (await hr.PutAsync($"api/Employees/{owner.EmployeeId}/documents/sync", form)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await QueryAsync(shared, db => db.EmployeeDocuments.Where(d => d.Id == pending).Select(d => new { d.IsDeleted, d.ReviewStatus }).SingleAsync()))
            .Should().Be(new { IsDeleted = false, ReviewStatus = DocumentReviewStatus.Pending }, "HR rejects a pending document, it is not dropped by a save");
    }
}
