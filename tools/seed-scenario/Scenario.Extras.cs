using System.Text.Json.Nodes;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.SeedScenario;

public sealed partial class Scenario
{
    private static JsonArray Items(JsonNode? data) =>
        data as JsonArray ?? data?["items"]?.AsArray() ?? data?["data"]?.AsArray()
        ?? throw new SeedFailure("expected a list: " + data?.ToJsonString()[..Math.Min(400, data.ToJsonString().Length)]);

    private async Task DocumentsAsync()
    {
        var hr1 = _a.Users["hrm1"];
        async Task<Guid> HrUpload(string key, int type, string name, DateOnly expiry)
        {
            var d = await api.PostFormAsync($"Employees/{_a.Users[key].EmployeeId}/documents", hr1, new Dictionary<string, object?>
            {
                ["EmployeeId"] = _a.Users[key].EmployeeId, ["DocumentType"] = type, ["DocumentName"] = name, ["Description"] = "Seed",
                ["ExpiryDate"] = expiry, ["File"] = FilePart.Pdf(name + ".pdf")
            }, $"HR uploads {key} {name}");
            return d?["id"] is { } id ? Guid.Parse(id.GetValue<string>()) : Guid.Empty;
        }
        async Task<Guid> SelfUpload(string key, int type, string name, DateOnly expiry)
        {
            var d = await api.PostFormAsync("Employees/me/documents", _a.Users[key], new Dictionary<string, object?>
            {
                ["DocumentType"] = type, ["DocumentName"] = name, ["Description"] = "Seed", ["ExpiryDate"] = expiry, ["File"] = FilePart.Pdf(name + ".pdf")
            }, $"{key} uploads {name}");
            return G(d, "id");
        }

        await HrUpload("e01", 1, "National ID", _r.AddYears(5));
        await HrUpload("e02", 1, "National ID (expiring)", _r.AddDays(20));
        await SelfUpload("e03", 4, "Bachelor certificate", _r.AddYears(10));
        var rejected = await SelfUpload("e04", 5, "Medical report", _r.AddMonths(6));
        await api.PostAsync($"Employees/documents/{rejected}/review", hr1, new { approve = false, note = "The scan is unreadable, please upload again." }, "reject e04 document");
        var approved = await SelfUpload("e05", 1, "National ID", _r.AddYears(7));
        await api.PostAsync($"Employees/documents/{approved}/review", hr1, new { approve = true, note = "OK" }, "approve e05 document");
        _facts["documents"] = "e01 approved (HR), e02 expires in 20 days, e03 pending, e04 rejected, e05 approved";
    }

    private async Task PerformanceAsync()
    {
        var hr1 = _a.Users["hrm1"];
        var dm1 = _a.Users["dm1"];
        Guid First(JsonNode? list, string contains) =>
            G(Items(list).FirstOrDefault(x => (x?["nameEn"]?.GetValue<string>() ?? "").Contains(contains, StringComparison.OrdinalIgnoreCase)) ?? Items(list)[0], "id");
        var statuses = await api.GetAsync("Lookups/goal-statuses", hr1, "goal statuses");
        var priorities = await api.GetAsync("Lookups/goal-priorities", hr1, "goal priorities");
        var reviewTypes = await api.GetAsync("Lookups/review-types", hr1, "review types");

        var kpi1 = G(await api.PostAsync("KPIs", hr1, new { nameAr = "تحقيق المستهدف", nameEn = "Sales target", category = "Sales", weight = 60, measurementCriteria = "Monthly target reached", departmentId = _a.Departments["Sales"] }, "KPI 1"), "id");
        var kpi2 = G(await api.PostAsync("KPIs", hr1, new { nameAr = "رضا العملاء", nameEn = "Customer satisfaction", category = "Sales", weight = 40, measurementCriteria = "Survey score", departmentId = _a.Departments["Sales"] }, "KPI 2"), "id");

        var goal = G(await api.PostAsync("Goals", dm1, new
        {
            employeeId = _a.Users["e01"].EmployeeId, titleAr = "إغلاق الحسابات بسرعة", titleEn = "Close the books faster", descriptionEn = "Month-end in 3 days",
            startDate = D(M(1)), targetDate = D(M(3).AddMonths(1).AddDays(-1)), statusId = First(statuses, "Progress"), priorityId = First(priorities, "High")
        }, "goal e01"), "id");
        // Saving a milestone answers with the whole goal: the new milestone is in its list.
        var withMilestone = await api.PostAsync($"Goals/{goal}/milestones", dm1, new { titleAr = "أتمتة التسويات", titleEn = "Automate reconciliations", dueDate = D(M(2).AddDays(14)), notes = "Seed" }, "milestone");
        await api.MustAsync(HttpMethod.Patch, $"Goals/{goal}/milestones/{G(withMilestone?["milestones"]?[0], "id")}/completion", dm1, Api.Body(new { isCompleted = true }), "complete milestone");
        await api.PostAsync("Goals", dm1, new
        {
            employeeId = _a.Users["e02"].EmployeeId, titleEn = "Arrive on time", titleAr = "الالتزام بالمواعيد", startDate = D(M(2)), targetDate = D(M(3).AddMonths(2)),
            statusId = First(statuses, "Not"), priorityId = First(priorities, "Medium")
        }, "goal e02");

        var review = G(await api.PostAsync("PerformanceReviews", dm1, new
        {
            employeeId = _a.Users["e01"].EmployeeId, reviewTypeId = First(reviewTypes, "Quarter"), reviewPeriodStart = D(M(1)), reviewPeriodEnd = D(M(3).AddMonths(1).AddDays(-1)),
            strengthsEn = "Reliable", strengthsAr = "ملتزم", improvementAreasEn = "Reporting", commentsEn = "Good quarter"
        }, "review e01"), "id");
        await api.PutAsync($"PerformanceReviews/{review}/kpi-evaluations/{kpi1}", dm1, new { rating = 4.5, comments = "Target reached", evidence = "Sales report" }, "rate KPI 1");
        await api.PutAsync($"PerformanceReviews/{review}/kpi-evaluations/{kpi2}", dm1, new { rating = 4.0, comments = "Good survey", evidence = "Survey" }, "rate KPI 2");
        await api.PostAsync($"PerformanceReviews/{review}/submit", dm1, new { }, "submit review e01");
        await api.PostAsync($"PerformanceReviews/{review}/acknowledge", _a.Users["e01"], new { employeeComments = "Thank you" }, "e01 acknowledges");
        await api.PostAsync("PerformanceReviews", dm1, new
        {
            employeeId = _a.Users["e02"].EmployeeId, reviewTypeId = First(reviewTypes, "Quarter"), reviewPeriodStart = D(M(1)), reviewPeriodEnd = D(M(3).AddMonths(1).AddDays(-1)),
            commentsEn = "Draft"
        }, "review e02 (draft)");
        _facts["performance"] = "2 Sales KPIs; e01 goal with a completed milestone and a submitted, acknowledged review (4.5 and 4.0); e02 goal and a draft review";
    }

    private async Task LoginStatesAsync()
    {
        var hr1 = _a.Users["hrm1"];
        await LoadLookupsAsync(hr1);
        // The Users screen takes a first password from HR (D-15 minimum) and marks the account must-change (D-10).
        async Task<(Guid Id, string? Temporary)> NewUser(string key)
        {
            var first = $"Seed#{key}-2026first";
            var created = await api.PostAsync("Users", hr1, new
            {
                email = $"{key}@seeda.seed.test", fullName = $"Seed {key}", password = first, userName = $"{key}@seeda.seed.test", organizationId = _a.Id,
                branchRoles = new[] { new { branchId = _a.Branches[0], roleIds = new[] { _lookup["roles:Employee"] } } }
            }, $"create user {key}");
            var id = created?["id"] ?? created?["userId"];
            return (Guid.Parse(id!.GetValue<string>()), first);
        }

        // D-10: a new account must change its first password at first sign-in.
        var (_, temporary) = await NewUser("mustchange");
        _otherUsers.Add(new Session { Key = "mustchange", Username = "mustchange@seeda.seed.test", Password = temporary ?? "(not returned)", Role = "Employee",
            State = "must change the temporary password", Sees = "the change-password screen first (web and mobile)" });

        var (lockedId, lockedTemp) = await NewUser("locked");
        await api.PostAsync($"Users/{lockedId}/deactivate", hr1, new { }, "deactivate user");
        _otherUsers.Add(new Session { Key = "locked", Username = "locked@seeda.seed.test", Password = lockedTemp ?? "(not returned)", Role = "Employee",
            State = "deactivated", Sees = "sign-in refused (account disabled)" });

        // A company whose trial ended and one whose subscription ended.
        var trial = await api.PostAsync("Organizations/full", superAdmin, CompanyBody("SEEDTRIAL", "Seed Trial Co", "BASIC", trialDays: 14), "trial company");
        var expired = await api.PostAsync("Organizations/full", superAdmin, CompanyBody("SEEDEXP", "Seed Expired Co", "BASIC", trialDays: null), "expired company");
        await api.PutAsync($"Organizations/{G(expired, "organizationId")}/subscription", superAdmin, new
        {
            subscriptionPlanId = Plan("BASIC"), subscriptionStartDate = D(M(1).AddYears(-1)), subscriptionEndDate = D(_r.AddDays(-1)), billingCycle = "Monthly"
        }, "end the subscription yesterday");

        // Direct write: time has to pass for a trial to run out, and no endpoint moves its end date. The trial started
        // today through the API; this moves its end to yesterday.
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            CurrentUser.BypassScopeFilters = true;
            try
            {
                var id = G(trial, "organizationId");
                var org = await db.Organizations.IgnoreQueryFilters().FirstAsync(o => o.Id == id);
                // Creating a trial company sets both dates to the trial's end; move both, as time passing would.
                org.TrialEndDate = _r.AddDays(-1).ToDateTime(TimeOnly.MinValue);
                org.SubscriptionEndDate = org.TrialEndDate;
                await db.SaveChangesAsync();
            }
            finally { CurrentUser.BypassScopeFilters = false; }
        }
        _directWrites.Add("Organizations.TrialEndDate and SubscriptionEndDate of SEEDTRIAL set to R-1 (creation sets both to the trial end): a trial only ends with time, and no endpoint changes it.");

        foreach (var (code, state) in new[] { ("SEEDTRIAL", "trial ended"), ("SEEDEXP", "subscription ended") })
        {
            var s = new Session { Key = code.ToLowerInvariant() + "-oa", Username = $"oa@{code.ToLowerInvariant()}.seed.test", Password = "Seed#oa-2026x", Role = "OrganizationAdmin",
                State = state, Sees = state == "trial ended" ? "sign-in refused: Auth.TrialExpired" : "sign-in refused: Auth.SubscriptionExpired" };
            var r = await api.SendAsync(HttpMethod.Post, "Auth/login", null, Api.Body(new { username = s.Username, password = s.Password }));
            s.Sees += $" (seed saw {r.Status} {r.Json?["code"]?.GetValue<string>()})";
            _otherUsers.Add(s);
        }
    }

    private object CompanyBody(string code, string en, string plan, int? trialDays) => new
    {
        organization = new
        {
            nameAr = en, nameEn = en, code, email = $"info@{code.ToLowerInvariant()}.seed.test", country = "Egypt", city = "Cairo",
            timeZone = "Egypt Standard Time", currency = "EGP", weekStartDay = "Sunday", defaultLanguage = "ar",
            subscriptionPlanId = Plan(plan), isTrialPeriod = trialDays is not null, trialDays
        },
        branches = new[] { Branch(code + "-1", en + " Office", en + " مكتب", true, LatB1, LonB1, false) },
        departments = new[] { new { nameAr = "الموارد البشرية", nameEn = "Human Resources", code = "HR", sortOrder = 1, isHrDepartment = true } },
        jobTitles = new[] { new { titleAr = "موظف", titleEn = "Staff", code = "STF", level = 1, minSalary = 3000, maxSalary = 150000, sortOrder = 1 } },
        adminUser = new { email = $"oa@{code.ToLowerInvariant()}.seed.test", fullName = en + " Admin", password = "Seed#oa-2026x", userName = $"oa@{code.ToLowerInvariant()}.seed.test" },
        hrManagerUser = new { email = $"hrm@{code.ToLowerInvariant()}.seed.test", fullName = en + " HR", password = "Seed#hrm-2026x", userName = $"hrm@{code.ToLowerInvariant()}.seed.test" }
    };

    private async Task BillingAsync()
    {
        foreach (var m in new[] { M(1), M(2), M(3) })
        {
            SetClock(CairoToUtc(m.AddMonths(1), new TimeOnly(9, 0)));
            await api.PostAsync("Organizations/invoices/generate-monthly", superAdmin, new { year = m.Year, month = m.Month, dueInDays = 15 }, $"invoices {m:yyyy-MM}");
        }
        SetClock(CairoToUtc(_r, new TimeOnly(13, 0)));
        var invoices = Items(await api.GetAsync("Organizations/invoices/super-admin?pageNumber=1&pageSize=100", superAdmin, "invoices"));
        _facts["invoices"] = invoices.DeepClone();
        foreach (var inv in invoices)
        {
            var org = inv?["organizationId"]?.GetValue<string>();
            // The billed month is the invoice period's start.
            int? month = DateTime.TryParse(inv?["periodStartDate"]?.GetValue<string>(), out var start) ? start.Month : null;
            if (org != _a.Id.ToString() || month is null || month == M(3).Month) continue;
            await api.PutAsync($"Organizations/invoices/{G(inv, "id")}/collect", superAdmin, new
            {
                paymentMethod = "BankTransfer", paymentReference = $"SEED-{month}", paidDate = D(_r.AddDays(-1)), notes = "Seed", amount = inv?["totalAmount"]?.GetValue<decimal>()
            }, "collect invoice");
        }
    }

    private async Task NotificationsAsync()
    {
        await api.PostAsync("Notifications/read-all", _a.Users["e01"], new { }, "e01 reads all");
        var list = await api.GetAsync("Notifications?pageNumber=1&pageSize=20", _a.Users["e04"], "e04 notifications");
        var first = (list?["items"] ?? list)?.AsArray().FirstOrDefault();
        if (first is not null)
            await api.PostAsync($"Notifications/{G(first, "id")}/read", _a.Users["e04"], new { }, "e04 reads one");
    }
}
