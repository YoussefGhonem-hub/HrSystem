using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Storage.AWS3.Services;

namespace HrSystem.IntegrationTests.Requests;

/// <summary>
/// 7.1: the request detail fields that were never written. Training keeps the approved budget and, once it took
/// place, the certificate (recorded by HR; the request becomes Completed). Feedback keeps HR's reply, and
/// anonymous feedback is accepted only on types that allow it.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class RequestDetailFieldsTests
{
    private readonly SqlServerFixture _sql;

    public RequestDetailFieldsTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Training_Budget_Approved_Then_HR_Records_The_Certificate()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        // Training requires an attachment (parent type): submit through an app with in-memory storage.
        await using var app = shared.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IStorageService>();
            services.AddSingleton<IStorageService, FakeStorageService>();
        }));
        var employee = app.CreateClient();
        employee.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await shared.Api.TokenAsync(owner));
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var typeId = Guid.NewGuid();
        await WithDbAsync(shared, async db =>
        {
            var suffix = Guid.NewGuid().ToString("N")[..6];
            db.TrainingTypes.Add(new TrainingType
            {
                Id = typeId, TenantId = shared.World.A.OrganizationId, NameEn = "Course " + suffix, NameAr = "دورة " + suffix,
                RequiresManagerApproval = false, IsActive = true
            });
            await db.SaveChangesAsync();
        });

        var start = DateTime.UtcNow.Date.AddDays(-3);
        var submit = await employee.PostAsync("api/EmployeeRequests/training", new MultipartFormDataContent
        {
            { new StringContent("Cloud course"), "Title" },
            { new StringContent(typeId.ToString()), "TrainingTypeId" },
            { new StringContent("Cloud basics"), "TrainingName" },
            { new StringContent(start.ToString("yyyy-MM-dd")), "TrainingStartDate" },
            { new StringContent(start.AddDays(1).ToString("yyyy-MM-dd")), "TrainingEndDate" },
            { new StringContent("2"), "DurationDays" },
            { new StringContent("1500.50"), "EstimatedCost" },
            { Pdf(), "Attachment", "agenda.pdf" }
        });
        submit.StatusCode.Should().Be(HttpStatusCode.OK, await submit.Content.ReadAsStringAsync());
        var requestId = await RequestIdAsync(shared, owner.EmployeeId!.Value, "Cloud course");

        // Completing before approval is refused.
        (await hr.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/training-completion", new { certificationObtained = true }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var approve = await hr.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval",
            new { isApproved = true, trainingApprovedBudget = 1200m });
        approve.StatusCode.Should().Be(HttpStatusCode.OK, await approve.Content.ReadAsStringAsync());
        (await TrainingAsync(shared, requestId)).ApprovedBudget.Should().Be(1200m);

        // The employee cannot complete (and certify) their own training.
        (await employee.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/training-completion", new { certificationObtained = true }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await hr.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/training-completion",
            new { certificationObtained = true, certificateUrl = "javascript:alert(1)" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "only http(s) certificate links");

        var complete = await hr.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/training-completion",
            new { certificationObtained = true, certificateUrl = "https://certs.example.com/abc" });
        complete.StatusCode.Should().Be(HttpStatusCode.OK, await complete.Content.ReadAsStringAsync());

        var detail = await TrainingAsync(shared, requestId);
        detail.CertificationObtained.Should().BeTrue();
        detail.CertificateUrl.Should().Be("https://certs.example.com/abc");
        (await QueryAsync(shared, db => db.EmployeeRequests.IgnoreQueryFilters().Where(r => r.Id == requestId).Select(r => r.Status).SingleAsync()))
            .Should().Be(EmployeeRequestStatus.Completed);

        // Without a budget from HR, the estimated cost is approved.
        var second = await employee.PostAsync("api/EmployeeRequests/training", new MultipartFormDataContent
        {
            { new StringContent("Second course"), "Title" },
            { new StringContent(typeId.ToString()), "TrainingTypeId" },
            { new StringContent("Advanced"), "TrainingName" },
            { new StringContent(start.ToString("yyyy-MM-dd")), "TrainingStartDate" },
            { new StringContent(start.ToString("yyyy-MM-dd")), "TrainingEndDate" },
            { new StringContent("1"), "DurationDays" },
            { new StringContent("800"), "EstimatedCost" },
            { Pdf(), "Attachment", "agenda.pdf" }
        });
        second.StatusCode.Should().Be(HttpStatusCode.OK, await second.Content.ReadAsStringAsync());
        var secondId = await RequestIdAsync(shared, owner.EmployeeId!.Value, "Second course");
        (await hr.PostAsJsonAsync($"api/EmployeeRequests/{secondId}/approval", new { isApproved = true }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await TrainingAsync(shared, secondId)).ApprovedBudget.Should().Be(800m);
    }

    [Fact]
    public async Task Feedback_Anonymous_Only_Where_Allowed_And_HR_Reply_Is_Kept()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var employee = await shared.Api.AsAsync(owner);
        var named = Guid.NewGuid();
        var open = Guid.NewGuid();
        await WithDbAsync(shared, async db =>
        {
            var suffix = Guid.NewGuid().ToString("N")[..6];
            db.FeedbackTypes.AddRange(
                new FeedbackType
                {
                    Id = named, TenantId = shared.World.A.OrganizationId, NameEn = "Named " + suffix, NameAr = "باسم " + suffix,
                    IsAnonymousAllowed = false, RequiresManagerApproval = false, IsActive = true
                },
                new FeedbackType
                {
                    Id = open, TenantId = shared.World.A.OrganizationId, NameEn = "Open " + suffix, NameAr = "مفتوح " + suffix,
                    IsAnonymousAllowed = true, RequiresManagerApproval = false, IsActive = true
                });
            await db.SaveChangesAsync();
        });

        MultipartFormDataContent Body(string title, Guid typeId, bool anonymous) => new()
        {
            { new StringContent(title), "Title" },
            { new StringContent(typeId.ToString()), "FeedbackTypeId" },
            { new StringContent("The coffee machine is broken"), "FeedbackContent" },
            { new StringContent(anonymous ? "true" : "false"), "IsAnonymous" },
            { new StringContent("true"), "ResponseRequired" }
        };

        var refused = await employee.PostAsync("api/EmployeeRequests/feedback", Body("Anonymous named", named, true));
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("Feedback.AnonymousNotAllowed");

        (await employee.PostAsync("api/EmployeeRequests/feedback", Body("Anonymous open", open, true)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var submit = await employee.PostAsync("api/EmployeeRequests/feedback", Body("Signed feedback", named, false));
        submit.StatusCode.Should().Be(HttpStatusCode.OK, await submit.Content.ReadAsStringAsync());

        var requestId = await RequestIdAsync(shared, owner.EmployeeId!.Value, "Signed feedback");
        var approve = await (await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager)))
            .PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true, feedbackResponse = "  Fixed today, thanks.  " });
        approve.StatusCode.Should().Be(HttpStatusCode.OK, await approve.Content.ReadAsStringAsync());

        var detail = await QueryAsync(shared, db => db.FeedbackRequestDetails.IgnoreQueryFilters().SingleAsync(d => d.EmployeeRequestId == requestId));
        detail.ResponseContent.Should().Be("Fixed today, thanks.");
        detail.ResponseDate.Should().NotBeNull();

        // The employee sees the reply on their request.
        var read = await employee.GetAsync($"api/EmployeeRequests/{requestId}");
        (await read.Content.ReadAsStringAsync()).Should().Contain("Fixed today, thanks.");
    }

    private static ByteArrayContent Pdf()
    {
        var file = new ByteArrayContent("%PDF-1.4"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        return file;
    }

    private static Task<Guid> RequestIdAsync(SharedWorld shared, Guid employeeId, string title) =>
        QueryAsync(shared, db => db.EmployeeRequests.IgnoreQueryFilters()
            .Where(r => r.EmployeeId == employeeId && r.Title == title).Select(r => r.Id).SingleAsync());

    private static Task<TrainingRequestDetail> TrainingAsync(SharedWorld shared, Guid requestId) =>
        QueryAsync(shared, db => db.TrainingRequestDetails.IgnoreQueryFilters().AsNoTracking().SingleAsync(d => d.EmployeeRequestId == requestId));

    private static async Task WithDbAsync(SharedWorld shared, Func<ApplicationDbContext, Task> action)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try
        {
            await action(db);
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }

    private static async Task<T> QueryAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> query)
    {
        using var scope = shared.Factory.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }
}
