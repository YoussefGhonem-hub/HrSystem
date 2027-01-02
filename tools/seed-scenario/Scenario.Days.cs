using System.Text.Json.Nodes;

namespace HrSystem.SeedScenario;

public sealed partial class Scenario
{
    private sealed record DayEvent(DateTimeOffset At, int Order, string Label, Func<Task> Act);

    private readonly List<DayEvent> _events = [];
    private readonly Dictionary<string, Guid> _requests = [];
    private readonly List<object> _requestFacts = [];
    private readonly Dictionary<string, Guid> _types = [];
    private Guid _present;

    private void On(DateOnly date, int hour, int minute, string label, Func<Task> act) =>
        _events.Add(new DayEvent(CairoToUtc(date, new TimeOnly(hour, minute)), _events.Count, label, act));

    public DateOnly LastWorkingDayE09
    {
        get
        {
            var d = M(3).AddDays(14);
            while (!IsWorkingDay(d)) d = d.AddDays(-1);
            return d;
        }
    }

    /// <summary>Case 14's last working day: M3 working day 15, the day HR dismisses him.</summary>
    public DateOnly LastWorkingDayE14 => WorkingDay(M(3), 15);

    private async Task LoadRequestTypesAsync(Company c, string who)
    {
        var e = c.Users[who];
        foreach (var kind in new[] { "vacation", "permission", "overtime", "training", "attendance-correction", "miscellaneous", "personal", "feedback" })
        {
            var list = (await api.GetAsync($"Lookups/{kind}-types", e, kind + " types"))!.AsArray();
            if (list.Count == 0) throw new SeedFailure($"{c.Code} has no {kind} types");
            foreach (var t in list) _types[$"{c.Code}/{kind}:{S(t, "nameEn")}"] = G(t, "id");
            _types[$"{c.Code}/{kind}:*"] = G(list[0], "id");
        }
        if (c == _a)
        {
    foreach (var s in (await api.GetAsync("Lookups/attendance-statuses", _a.Users["hrm1"], "attendance statuses"))!.AsArray())
                if (S(s, "nameEn").Equals("Present", StringComparison.OrdinalIgnoreCase)) _present = G(s, "id");
            if (_present == Guid.Empty) throw new SeedFailure("no Present attendance status");
            }
    }

    private Guid Type(string kind, string contains, Company? company = null) =>
        _types.FirstOrDefault(t => t.Key.StartsWith((company ?? _a).Code + "/" + kind + ":") && t.Key.Contains(contains, StringComparison.OrdinalIgnoreCase)).Value is var id && id != Guid.Empty
            ? id : _types[(company ?? _a).Code + "/" + kind + ":*"];

    private async Task ReplayDaysAsync()
    {
        PlanAttendance();
        PlanRequests();
        PlanMoneyAndLeaving();

        // The attendance job (every 15 minutes on a server) closes each day: run it each morning of the replay.
        for (var d = M(1); d <= _r; d = d.AddDays(1))
        {
            var day = d;
            On(day, 8, 0, "attendance job", () => RunJobAsync(j => j.AttendanceAsync(CancellationToken.None)));
        }
        On(_r, 1, 0, "leave allocation job", () => RunJobAsync(j => j.LeaveAllocationAsync(CancellationToken.None)));

        foreach (var e in _events.OrderBy(e => e.At).ThenBy(e => e.Order))
        {
            SetClock(e.At);
            try
            {
                await e.Act();
            }
            catch (SeedFailure f)
            {
                throw new SeedFailure($"[{TimeZoneInfo.ConvertTime(e.At, Cairo):yyyy-MM-dd HH:mm} Cairo] {e.Label}: {f.Message}");
            }
        }
        _facts["requests"] = _requestFacts;
    }

    // ---- attendance ----

    private void PlanAttendance()
    {
        foreach (var p in PeopleA())
        {
            for (var d = M(1); d <= _r; d = d.AddDays(1))
            {
                if (d < p.Hire || !IsWorkingDay(d)) continue;
                if (p.Key == "e09" && d > LastWorkingDayE09) continue;
                if (p.Key == "e14" && d > LastWorkingDayE14) continue;
                var wd = WorkingDayIndex(d);
                var month = d.Month == M(1).Month ? 1 : d.Month == M(2).Month ? 2 : d.Month == M(3).Month ? 3 : 4;
                var day = d;
                switch (p.Key)
                {
                    case "e02":
                        Punches(p, day, wd % 4 == 1 ? (9, 40) : (8, 58), (17, 10));
                        break;
                    case "e03" when wd is 8 or 9:
                        break; // absent, no permission
                    case "e13" when month >= 3:
                        break; // absent the whole of M3, no permission (API-045)
                    case "e04" when month == 2 && wd is >= 11 and <= 15:
                        break; // approved annual leave
                    case "e01" when month == 3 && wd == 12:
                        Punches(p, day, (8, 55), (15, 0)); // approved early departure
                        break;
                    case "e06" when month == 2 && wd == 9:
                        Punches(p, day, (8, 57), (20, 0));
                        break;
                    case "e06" when month == 3 && wd == 7:
                        Punches(p, day, (8, 57), (19, 0));
                        break;
                    case "e07" when month == 2 && wd == 17:
                        Punches(p, day, (8, 52), null); // forgot to check out; corrected by request
                        break;
                    case "e11":
                        On(day, 21, 55, "e11 night in", () => PunchAsync(_a, "e11", 1, day));
                        On(day.AddDays(1), 6, 5, "e11 night out", () => PunchAsync(_a, "e11", 2, day));
                        break;
                    case "e12":
                        On(day, 18, 0, "e12 manual by HR", () => api.PostAsync("Attendance", _a.Users["hrm1"], new
                        {
                            employeeId = _a.Users["e12"].EmployeeId, date = day.ToString("yyyy-MM-dd"), checkInTime = "09:00:00",
                            checkOutTime = "17:00:00", statusId = _present, notes = "Entered by HR (seed)"
                        }, "manual attendance"));
                        break;
                    default:
                        Punches(p, day, (8, 55), (17, 5));
                        break;
                }
            }
        }

        // Company B: everyone punches every M3 working day (its only payroll month); isolation checks use these rows.
        foreach (var key in PeopleB().Select(p => p.Key))
            for (var day = M(3); day < M(4); day = day.AddDays(1))
            {
                if (!IsWorkingDay(day)) continue;
                var k = key;
                var d = day;
                On(d, 8, 50, $"{k} in", () => PunchAsync(_b, k, 1, d));
                On(d, 17, 0, $"{k} out", () => PunchAsync(_b, k, 2, d));
            }
    }

    private void Punches(Person p, DateOnly day, (int H, int M) checkIn, (int H, int M)? checkOut)
    {
        On(day, checkIn.H, checkIn.M, $"{p.Key} in", () => PunchAsync(_a, p.Key, 1, day));
        if (checkOut is { } o) On(day, o.H, o.M, $"{p.Key} out", () => PunchAsync(_a, p.Key, 2, day));
    }

    private Task PunchAsync(Company c, string key, int punchType, DateOnly shiftDate)
    {
        var branch = c == _a ? _a.People[key].Branch : 1;
        var (lat, lon) = c == _b ? (LatB1, LonB1) : branch == 1 ? (LatA1, LonA1) : (LatA2, LonA2);
        return api.MustAsync(HttpMethod.Post, "Attendance/check", c.Users[key],
            Api.Body(new { punchType, method = 2, latitude = lat, longitude = lon, deviceId = $"seed-device-{c.Code}-{key}" }),
            $"{key} {(punchType == 1 ? "check in" : "check out")}",
            new Dictionary<string, string> { ["Idempotency-Key"] = $"seed-{c.Code}-{key}-{shiftDate:yyyyMMdd}-{punchType}" });
    }

    // ---- requests ----

    private static Guid RequestId(JsonNode? created) =>
        Guid.Parse((created?["id"] ?? created?["requestId"] ?? created?["employeeRequestId"])?.GetValue<string>()
                   ?? throw new SeedFailure("no request id in " + created?.ToJsonString()));

    private void Submit(DateOnly day, int hour, string name, Company c, string who, string kind, Dictionary<string, object?> form, string expected)
    {
        On(day, hour, 0, $"{who} submits {name}", async () =>
        {
            form.TryAdd("Title", name);
            form.TryAdd("Description", name);
            var created = await api.PostFormAsync($"EmployeeRequests/{kind}", c.Users[who], form, $"{who} {kind} request '{name}'");
            _requests[name] = RequestId(created);
            _requestFacts.Add(new { name, who, kind, id = _requests[name], expected });
        });
    }

    private void Decide(DateOnly day, int hour, string name, Company c, string actor, bool approve, object? extra = null)
    {
        On(day, hour, 0, $"{actor} {(approve ? "approves" : "rejects")} {name}", () =>
        {
            var body = new JsonObject { ["isApproved"] = approve, ["comments"] = approve ? "Approved (seed)" : "Rejected (seed)" };
            if (extra is not null)
                foreach (var (k, v) in JsonSerializerNode(extra)) body[k] = v?.DeepClone();
            return api.PostAsync($"EmployeeRequests/{_requests[name]}/approval", c.Users[actor], body, $"{actor} decides '{name}'");
        });
    }

    private static JsonObject JsonSerializerNode(object o) => (JsonObject)System.Text.Json.JsonSerializer.SerializeToNode(o, Api.Json)!;

    private void CancelRequest(DateOnly day, int hour, string name, Company c, string who) =>
        On(day, hour, 0, $"{who} cancels {name}", () =>
            api.PostAsync($"EmployeeRequests/{_requests[name]}/cancel", c.Users[who], new { reason = "Plans changed (seed)" }, $"{who} cancels '{name}'"));

    private static string D(DateOnly d) => d.ToString("yyyy-MM-dd");

    private DateOnly NextWorkingDay(DateOnly d)
    {
        do d = d.AddDays(1); while (!IsWorkingDay(d));
        return d;
    }

    private void PlanRequests()
    {
        var m1 = M(1);
        var m2 = M(2);
        var m3 = M(3);
        Dictionary<string, object?> Vacation(DateOnly from, DateOnly to, int days, Company? c = null) => new()
        {
            ["StartDate"] = D(from), ["EndDate"] = D(to), ["VacationTypeId"] = Type("vacation", "Annual", c), ["TotalDays"] = days,
            ["IsHalfDay"] = false, ["EmergencyContactName"] = "Family", ["EmergencyContactPhone"] = "01000000000"
        };
        Dictionary<string, object?> Permission(DateOnly date, string from, string to, double hours, string type) => new()
        {
            ["PermissionDate"] = D(date), ["FromTime"] = from, ["ToTime"] = to, ["TotalHours"] = hours,
            ["PermissionTypeId"] = Type("permission", type), ["Reason"] = "Personal errand"
        };
        Dictionary<string, object?> Overtime(DateOnly date, string hours) => new()
        {
            ["OvertimeTypeId"] = Type("overtime", "Regular"), ["OvertimeDate"] = D(date), ["PlannedHours"] = hours,
            ["ProjectCode"] = "REL-1", ["TaskDescription"] = "Release support"
        };
        Dictionary<string, object?> Training(DateOnly from, int days) => new()
        {
            ["TrainingTypeId"] = Type("training", ""), ["TrainingName"] = "Excel for finance", ["TrainingProvider"] = "Seed Academy",
            ["TrainingLocation"] = "Cairo", ["TrainingStartDate"] = D(from), ["TrainingEndDate"] = D(from.AddDays(days - 1)),
            ["DurationDays"] = days, ["EstimatedCost"] = 3000m, ["Currency"] = "EGP", ["Objectives"] = "Reporting", ["ExpectedOutcome"] = "Faster closing",
            // The default Training type asks for an attachment (RequireAttachment): the course brochure.
            ["Attachment"] = FilePart.Pdf("training-brochure.pdf")
        };
        Dictionary<string, object?> Correction(DateOnly date, string time) => new()
        {
            ["AttendanceCorrectionTypeId"] = Type("attendance-correction", "Out"), ["AttendanceDate"] = D(date), ["CorrectedTime"] = time,
            ["Reason"] = "Forgot to punch"
        };
        Dictionary<string, object?> Misc(DateOnly date, string what) => new()
        {
            ["StartDate"] = D(date), ["EndDate"] = D(date), ["MiscellaneousTypeId"] = Type("miscellaneous", what), ["AdditionalNotes"] = what,
            ["ReferenceNumber"] = "REF-" + date.DayNumber, ["Priority"] = "Normal", ["ExpectedCompletionDate"] = D(date.AddDays(3))
        };
        Dictionary<string, object?> Personal(DateOnly date, string type, string reason) => new()
        {
            ["StartDate"] = D(date), ["EndDate"] = D(date), ["PersonalTypeId"] = Type("personal", type), ["Reason"] = reason,
            ["IsUrgent"] = false, ["RequiresConfidentiality"] = false, ["PreferredContactMethod"] = "Phone", ["AdditionalContactInfo"] = "-"
        };
        Dictionary<string, object?> Feedback(bool anonymous, int rating) => new()
        {
            ["FeedbackTypeId"] = Type("feedback", ""), ["FeedbackContent"] = "The new punch screen is faster.", ["IsAnonymous"] = anonymous,
            ["Rating"] = rating, ["TargetDepartment"] = "HR", ["TargetPerson"] = "-", ["SuggestedImprovement"] = "Dark mode", ["ResponseRequired"] = true
        };

        // 1. Vacation: approved (case 4), rejected, cancelled, pending (case 5), pending at HR (case 1).
        var e04From = WorkingDay(m2, 11);
        var e04To = WorkingDay(m2, 15);
        Submit(WorkingDay(m2, 5), 10, "V1 case 4 annual leave", _a, "e04", "vacation", Vacation(e04From, e04To, 5), "Approved");
        Decide(WorkingDay(m2, 5), 12, "V1 case 4 annual leave", _a, "dm1", true);
        Decide(WorkingDay(m2, 5), 14, "V1 case 4 annual leave", _a, "hrm1", true);

        Submit(WorkingDay(m1, 10), 10, "V2 case 5 rejected leave", _a, "e05", "vacation", Vacation(WorkingDay(m1, 14), WorkingDay(m1, 15), 2), "Rejected");
        Decide(WorkingDay(m1, 10), 12, "V2 case 5 rejected leave", _a, "dm1", false);

        Submit(WorkingDay(m3, 5), 10, "V3 case 5 cancelled leave", _a, "e05", "vacation", Vacation(WorkingDay(m3, 10), WorkingDay(m3, 11), 2), "Cancelled");
        CancelRequest(WorkingDay(m3, 6), 9, "V3 case 5 cancelled leave", _a, "e05");

        var futureFrom = NextWorkingDay(_r.AddDays(7));
        Submit(_r, 10, "V4 case 5 pending leave", _a, "e05", "vacation", Vacation(futureFrom, NextWorkingDay(futureFrom), 2), "Pending");

        var laterFrom = NextWorkingDay(_r.AddDays(35));
        Submit(WorkingDay(m3, 20), 10, "V5 case 1 leave waiting for HR", _a, "e01", "vacation", Vacation(laterFrom, NextWorkingDay(laterFrom), 2), "PendingHR");
        Decide(WorkingDay(m3, 20), 12, "V5 case 1 leave waiting for HR", _a, "dm1", true);

        // 2. Permission: approved (case 1 leaves early), rejected, pending, cancelled.
        Submit(WorkingDay(m3, 11), 10, "P1 case 1 early departure", _a, "e01", "permission", Permission(WorkingDay(m3, 12), "15:00:00", "17:00:00", 2, "Early"), "Approved");
        Decide(WorkingDay(m3, 11), 12, "P1 case 1 early departure", _a, "dm1", true);
        Decide(WorkingDay(m3, 11), 14, "P1 case 1 early departure", _a, "hrm1", true);
        Submit(WorkingDay(m2, 2), 10, "P2 case 2 rejected permission", _a, "e02", "permission", Permission(WorkingDay(m2, 3), "09:00:00", "10:00:00", 1, "Late"), "Rejected");
        Decide(WorkingDay(m2, 2), 12, "P2 case 2 rejected permission", _a, "dm1", false);
        var lastM3 = WorkingDay(m3, 23);
        Submit(WorkingDay(m3, 22), 10, "P3 case 3 pending permission", _a, "e03", "permission", Permission(lastM3, "15:00:00", "16:00:00", 1, "Early"), "Pending");
        Submit(WorkingDay(m3, 19), 10, "P4 case 7 cancelled permission", _a, "e07", "permission", Permission(WorkingDay(m3, 20), "15:00:00", "17:00:00", 2, "Early"), "Cancelled");
        CancelRequest(WorkingDay(m3, 19), 15, "P4 case 7 cancelled permission", _a, "e07");

        // 3. Overtime: case 6 approved twice, rejected once; case 10 pending.
        var ot1 = WorkingDay(m2, 9);
        Submit(ot1, 20, "O1 case 6 overtime 3h", _a, "e06", "overtime", Overtime(ot1, "03:00:00"), "Approved");
        Decide(NextWorkingDay(ot1), 10, "O1 case 6 overtime 3h", _a, "dm2", true);
        Decide(NextWorkingDay(ot1), 11, "O1 case 6 overtime 3h", _a, "hrm2", true);
        var ot2 = WorkingDay(m3, 7);
        Submit(ot2, 19, "O2 case 6 overtime 2h", _a, "e06", "overtime", Overtime(ot2, "02:00:00"), "Approved");
        Decide(NextWorkingDay(ot2), 10, "O2 case 6 overtime 2h", _a, "dm2", true);
        Decide(NextWorkingDay(ot2), 11, "O2 case 6 overtime 2h", _a, "hrm2", true);
        var ot3 = WorkingDay(m3, 15);
        Submit(ot3, 18, "O3 case 6 rejected overtime", _a, "e06", "overtime", Overtime(ot3, "01:00:00"), "Rejected");
        Decide(NextWorkingDay(ot3), 10, "O3 case 6 rejected overtime", _a, "dm2", false);
        Submit(WorkingDay(m3, 18), 18, "O4 case 10 pending overtime", _a, "e10", "overtime", Overtime(WorkingDay(m3, 18), "02:00:00"), "Pending");

        // 4. Training: approved, pending, rejected.
        Submit(WorkingDay(m3, 3), 10, "T1 case 1 training", _a, "e01", "training", Training(NextWorkingDay(_r.AddDays(30)), 3), "Approved");
        Decide(WorkingDay(m3, 3), 12, "T1 case 1 training", _a, "dm1", true);
        Decide(WorkingDay(m3, 3), 14, "T1 case 1 training", _a, "hrm1", true, new { trainingApprovedBudget = 3000m });
        Submit(WorkingDay(m3, 4), 10, "T2 case 3 pending training", _a, "e03", "training", Training(NextWorkingDay(_r.AddDays(40)), 2), "Pending");
        Submit(WorkingDay(m2, 4), 10, "T3 case 2 rejected training", _a, "e02", "training", Training(WorkingDay(m3, 1), 2), "Rejected");
        Decide(WorkingDay(m2, 4), 12, "T3 case 2 rejected training", _a, "dm1", false);

        // 5. Attendance correction: case 7's missing check-out approved; one pending, one rejected.
        var forgot = WorkingDay(m2, 17);
        Submit(NextWorkingDay(forgot), 9, "C1 case 7 missing check-out", _a, "e07", "attendance-correction", Correction(forgot, "17:00:00"), "Approved");
        Decide(NextWorkingDay(forgot), 11, "C1 case 7 missing check-out", _a, "dm1", true);
        Decide(NextWorkingDay(forgot), 13, "C1 case 7 missing check-out", _a, "hrm1", true);
        Submit(WorkingDay(m3, 21), 10, "C2 case 2 pending correction", _a, "e02", "attendance-correction", Correction(WorkingDay(m3, 21), "09:00:00"), "Pending");
        Submit(WorkingDay(m3, 3), 10, "C3 case 5 rejected correction", _a, "e05", "attendance-correction", Correction(WorkingDay(m3, 2), "08:30:00"), "Rejected");
        Decide(WorkingDay(m3, 3), 12, "C3 case 5 rejected correction", _a, "dm1", false);

        // 6. Miscellaneous: approved, pending, rejected.
        Submit(WorkingDay(m3, 2), 10, "X1 case 8 salary certificate", _a, "e08", "miscellaneous", Misc(WorkingDay(m3, 2), "Equipment"), "Approved");
        Decide(WorkingDay(m3, 2), 12, "X1 case 8 salary certificate", _a, "dm1", true);
        Decide(WorkingDay(m3, 2), 14, "X1 case 8 salary certificate", _a, "hrm1", true);
        Submit(WorkingDay(m3, 22), 10, "X2 case 5 pending request", _a, "e05", "miscellaneous", Misc(WorkingDay(m3, 22), "Government"), "Pending");
        Submit(WorkingDay(m2, 6), 10, "X3 case 3 rejected request", _a, "e03", "miscellaneous", Misc(WorkingDay(m2, 6), "Equipment"), "Rejected");
        Decide(WorkingDay(m2, 6), 12, "X3 case 3 rejected request", _a, "dm1", false);

        // 7. Personal: case 9 resigns (approved); pending; cancelled.
        var resignDay = WorkingDay(m2, 20);
        Submit(resignDay, 10, "R1 case 9 resignation", _a, "e09", "personal", Personal(LastWorkingDayE09, "Personal Matter", "Resignation, last day " + D(LastWorkingDayE09)), "Approved");
        Decide(resignDay, 12, "R1 case 9 resignation", _a, "dm1", true);
        Decide(resignDay, 14, "R1 case 9 resignation", _a, "hrm1", true);
        Submit(WorkingDay(m3, 16), 10, "R2 case 5 pending personal", _a, "e05", "personal", Personal(WorkingDay(m3, 23), "", "Bank letter"), "Pending");
        Submit(WorkingDay(m3, 8), 10, "R3 case 10 cancelled personal", _a, "e10", "personal", Personal(WorkingDay(m3, 9), "", "Bank letter"), "Cancelled");
        CancelRequest(WorkingDay(m3, 8), 11, "R3 case 10 cancelled personal", _a, "e10");

        // 8. Feedback: answered, pending (anonymous), rejected.
        Submit(WorkingDay(m2, 8), 10, "F1 case 1 feedback", _a, "e01", "feedback", Feedback(false, 5), "Approved");
        // Feedback types have no manager step (RequiresManagerApproval = false in the default sub-types): HR answers.
        Decide(WorkingDay(m2, 8), 14, "F1 case 1 feedback", _a, "hrm1", true, new { feedbackResponse = "Thank you, noted." });
        Submit(WorkingDay(m3, 10), 10, "F2 case 12 anonymous feedback", _a, "e12", "feedback", Feedback(true, 3), "Pending");
        Submit(WorkingDay(m1, 12), 10, "F3 case 2 rejected feedback", _a, "e02", "feedback", Feedback(false, 2), "Rejected");
        Decide(WorkingDay(m1, 12), 12, "F3 case 2 rejected feedback", _a, "hrm1", false);

        // Company B: one pending leave (isolation checks).
        Submit(WorkingDay(m3, 3), 10, "B1 company B pending leave", _b, "b2", "vacation", Vacation(futureFrom, NextWorkingDay(futureFrom), 2, _b), "Pending");
    }
}
