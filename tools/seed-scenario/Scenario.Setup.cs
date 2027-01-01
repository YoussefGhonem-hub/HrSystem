using System.Text.Json.Nodes;

namespace HrSystem.SeedScenario;

public sealed partial class Scenario
{
    public const double LatA1 = 30.0444, LonA1 = 31.2357; // Cairo
    public const double LatA2 = 31.2001, LonA2 = 29.9187; // Alexandria
    public const double LatB1 = 30.0626, LonB1 = 31.2497;

    private JsonNode? _plans;

    private Guid Plan(string code) =>
        Guid.Parse(_plans!.AsArray().First(p => S(p, "code") == code)!["id"]!.GetValue<string>());

    private static object Schedule(string name, string start, string end, bool isDefault, int hours = 8) => new
    {
        name, startTime = start, endTime = end, breakDuration = (string?)null, workingHoursPerDay = hours, workingDaysPerWeek = 5,
        gracePeriodLate = "00:15:00", gracePeriodEarlyLeave = "00:00:00",
        isSunday = true, isMonday = true, isTuesday = true, isWednesday = true, isThursday = true, isFriday = false, isSaturday = false,
        isDefault, timeZone = "Egypt Standard Time"
    };

    private object Branch(string code, string en, string ar, bool hq, double lat, double lon, bool nightShift) => new
    {
        nameAr = ar, nameEn = en, code, countryId = "0000000a-0000-0000-0000-000000000001", city = en.Split(' ')[0],
        timeZone = "Egypt Standard Time", currency = "EGP", language = "ar", isHeadquarter = hq, latitude = lat, longitude = lon,
        openingDate = "2020-01-01T00:00:00",
        workSchedules = nightShift
            ? new[] { Schedule("Morning", "09:00:00", "17:00:00", true), Schedule("Night", "22:00:00", "06:00:00", false) }
            : new[] { Schedule("Morning", "09:00:00", "17:00:00", true) },
        holidays = Holidays.Select((h, i) => new
        {
            nameAr = i == 0 ? "عيد القوات المسلحة" : "عيد الميلاد المجيد",
            nameEn = i == 0 ? "Armed Forces Day" : "Coptic Christmas",
            date = h.ToString("yyyy-MM-dd") + "T00:00:00", year = h.Year, isRecurring = false, type = 1
        })
    };

    private async Task CreateCompaniesAsync()
    {
        _plans = await api.GetAsync("Organizations/subscription-plans", superAdmin, "plans");
        SetClock(CairoToUtc(M(1).AddMonths(-1), new TimeOnly(10, 0)));

        await CreateCompanyAsync(_a, "PROFESSIONAL", "Seed Company A", "شركة البذرة أ",
            [Branch("SEEDA-CAI", "Cairo HQ", "المقر الرئيسي - القاهرة", true, LatA1, LonA1, true),
             Branch("SEEDA-ALX", "Alexandria Branch", "فرع الإسكندرية", false, LatA2, LonA2, true)],
            [("HR", "الموارد البشرية", "Human Resources", true), ("SAL", "المبيعات", "Sales", false), ("TEC", "التقنية", "Technology", false), ("FIN", "المالية", "Finance", false)],
            [("MGR", "مدير", "Manager"), ("ACC", "محاسب", "Accountant"), ("ENG", "مهندس", "Engineer"), ("HRO", "أخصائي موارد بشرية", "HR Officer"), ("SNR", "أخصائي أول", "Senior Specialist")]);

        await CreateCompanyAsync(_b, "BASIC", "Seed Company B", "شركة البذرة ب",
            [Branch("SEEDB-CAI", "Company B Office", "مكتب الشركة ب", true, LatB1, LonB1, false)],
            [("HR", "الموارد البشرية", "Human Resources", true), ("OPS", "العمليات", "Operations", false)],
            [("MGR", "مدير", "Manager"), ("STF", "موظف", "Staff")]);
    }

    private async Task CreateCompanyAsync(Company c, string plan, string en, string ar, object[] branches,
        (string Code, string Ar, string En, bool Hr)[] departments, (string Code, string Ar, string En)[] jobs)
    {
        var oa = new Session { Key = "oa", Username = $"oa@{c.Code.ToLowerInvariant()}.seed.test", Password = "Seed#oa-2026x", Role = "OrganizationAdmin",
            State = "active", Sees = "the whole company: every branch, settings, payroll, end of service" };
        var hrm = new Session { Key = c == _a ? "hrm1" : "hrm", Username = $"{(c == _a ? "hrm1" : "hrm")}@{c.Code.ToLowerInvariant()}.seed.test",
            Password = $"Seed#{(c == _a ? "hrm1" : "hrm")}-2026x", Role = "HRManager", State = "active", Sees = "the head-office branch: employees, attendance, requests, payroll" };
        var body = new
        {
            organization = new
            {
                nameAr = ar, nameEn = en, code = c.Code, industry = "Services", email = $"info@{c.Code.ToLowerInvariant()}.seed.test",
                phoneNumber = "0223456789", country = "Egypt", city = "Cairo", timeZone = "Egypt Standard Time", currency = "EGP",
                weekStartDay = "Sunday", defaultLanguage = "ar", subscriptionPlanId = Plan(plan), isTrialPeriod = false
            },
            branches,
            departments = departments.Select((d, i) => new { nameAr = d.Ar, nameEn = d.En, code = d.Code, sortOrder = i + 1, isHrDepartment = d.Hr }),
            jobTitles = jobs.Select((j, i) => new { titleAr = j.Ar, titleEn = j.En, code = j.Code, level = 1, minSalary = 3000, maxSalary = 150000, sortOrder = i + 1 }),
            adminUser = new { email = oa.Username, fullName = $"{en} Admin", password = oa.Password, userName = oa.Username },
            hrManagerUser = new { email = hrm.Username, fullName = $"{en} HR Manager", password = hrm.Password, userName = hrm.Username }
        };
        var created = await api.PostAsync("Organizations/full", superAdmin, body, $"create {c.Code}");
        c.Id = G(created, "organizationId");
        foreach (var b in created!["branches"]!.AsArray()) c.Branches.Add(G(b, "branchId"));

        // The subscription started before the scenario's first month, so M1..M3 are billable (D-04).
        await api.PutAsync($"Organizations/{c.Id}/subscription", superAdmin,
            new { subscriptionPlanId = Plan(plan), subscriptionStartDate = M(1).AddMonths(-1).ToString("yyyy-MM-dd"), billingCycle = "Monthly" },
            $"{c.Code} subscription start");

        await api.LoginAsync(oa);
        await api.LoginAsync(hrm);
        c.Users[oa.Key] = oa;
        c.Users[hrm.Key] = hrm;
        foreach (var d in (await api.GetAsync("Lookups/departments", oa, "departments"))!.AsArray())
            c.Departments[S(d, "nameEn")] = G(d, "id");
        foreach (var j in (await api.GetAsync("Lookups/job-titles", oa, "job titles"))!.AsArray())
            c.Jobs[S(j, "titleEn")] = G(j, "id");
    }

    private async Task ConfigureCompanyAAsync()
    {
        var oa = _a.Users["oa"];
        await ConfigureAttendanceAsync(_a, oa, [(LatA1, LonA1, "Cairo HQ gate"), (LatA2, LonA2, "Alexandria gate")]);

        // D-13: this company deducts lateness (case 2 needs it); absence is deducted too (PAY-03).
        await api.PutAsync($"Organizations/{_a.Id}/payroll-settings", oa,
            new { cycleType = 1, deductAbsence = true, deductLateness = true, notes = "Seed: monthly calendar cycle" }, "A payroll settings");

        // End of service: the company's own rules (the Egypt template is blocked until legal review, D-06).
        var policy = await api.PostAsync("end-of-service/policies", oa, new { template = 0, name = "Company rules", isOrganizationDefault = true }, "A EOS policy");
        var policyId = G(policy, "id");
        await api.PutAsync($"end-of-service/policies/{policyId}", oa, new
        {
            id = policyId, name = "Company rules", templateCode = 0, wageBasis = 1, dailyRateDivisor = 30, minServiceDaysForEligibility = 365,
            capInMonthsOfWage = (double?)null, countUnpaidSuspensionInService = false, prorateFractionalYear = true, paymentDeadlineDays = 14,
            isActive = true, isOrganizationDefault = true, requiresLegalReview = false,
            tiers = new object[] { new { fromYears = 0, toYears = (double?)5, wageDaysPerYear = 15 }, new { fromYears = 5, toYears = (double?)null, wageDaysPerYear = 30 } },
            reductionRules = new object[]
            {
                new { reason = 1, fromYears = 0, toYears = (double?)2, percent = 0 },
                new { reason = 1, fromYears = 2, toYears = (double?)5, percent = 50 },
                new { reason = 1, fromYears = 5, toYears = (double?)null, percent = 100 }
            },
            reasonRules = new object[] { new { reason = 1, outcome = 2 }, new { reason = 3, outcome = 3 }, new { reason = 2, outcome = 1 } },
            branchIds = Array.Empty<Guid>()
        }, "A EOS policy rules");
        _facts["eosPolicy"] = "custom: 15 wage days a year for years 0-5, 30 after; resignation 0% under 2 years, 50% 2-5, 100% 5+; basic only; daily = basic/30";

        await api.PostAsync("Payroll/bank-export-profiles", oa, new
        {
            profileName = "NBE salaries", bankName = "National Bank of Egypt", companyAccountNumber = "1002003004005",
            companyAccountName = "Seed Company A", currency = "EGP", bicCode = "NBEGEGCX", narrative = "Salaries", isDefault = true
        }, "A bank profile");
    }

    private async Task ConfigureAttendanceAsync(Company c, Session oa, (double Lat, double Lon, string Name)[] points)
    {
        for (var i = 0; i < c.Branches.Count; i++)
        {
            var branchId = c.Branches[i];
            await api.PutAsync($"Attendance/branches/{branchId}/settings", oa, new
            {
                branchId, primaryMethod = 2, allowFaceId = false, allowLocation = true, allowExcelImport = false, allowFingerprint = false,
                allowManual = true, requireLocationValidation = true, defaultGeofenceRadiusMeters = 200, autoCheckoutEnabled = false,
                autoCheckoutTime = (string?)null, faceIdConfidenceThreshold = 0.8, faceIdRequireLiveness = false, excelImportSkipDuplicates = true,
                excelDateFormat = (string?)null, allowMultipleCheckInsPerDay = false, minCheckInDurationMinutes = 0,
                notes = "Seed: location and HR manual", missingCheckoutPolicy = 3
            }, $"{c.Code} branch {i + 1} attendance settings");
            var point = await api.PostAsync($"Attendance/branches/{branchId}/check-in-points", oa, new
            {
                branchId, nameAr = "البوابة", nameEn = points[i].Name, latitude = points[i].Lat, longitude = points[i].Lon, radiusMeters = 200,
                isCheckInPoint = true, isCheckOutPoint = true, isActive = true, address = points[i].Name, displayOrder = 1
            }, $"{c.Code} branch {i + 1} check-in point");
            c.CheckInPoints[$"b{i + 1}"] = point?["id"] is { } id ? Guid.Parse(id.GetValue<string>()) : Guid.Empty;
        }
    }
}
