using System.Text.Json.Nodes;

namespace HrSystem.SeedScenario;

public sealed partial class Scenario
{
    private readonly Dictionary<string, Guid> _lookup = [];

    private async Task LoadLookupsAsync(Session as_)
    {
        if (_lookup.Count > 0) return;
        foreach (var (path, prop) in new[] { ("genders", "nameEn"), ("marital-statuses", "nameEn"), ("contract-types", "nameEn"), ("roles", "code") })
            foreach (var x in (await api.GetAsync("Lookups/" + path, as_, path))!.AsArray())
                _lookup[$"{path}:{S(x, prop)}"] = G(x, "id");
    }

    private static Dictionary<string, object?> Allowance(string en, string ar, decimal amount, bool taxable, bool insurable) => new()
    {
        ["nameAr"] = ar, ["nameEn"] = en, ["isTaxable"] = taxable, ["isSubjectToInsurance"] = insurable,
        ["includeInEndOfService"] = false, ["amount"] = amount, ["isPercentage"] = false
    };

    private static Dictionary<string, object?> Deduction(string en, string ar, decimal amount) => new()
    {
        ["nameAr"] = ar, ["nameEn"] = en, ["isRecurring"] = true, ["amount"] = amount, ["isPercentage"] = false
    };

    /// <summary>Company A: four staff accounts and the fourteen cases (EXPECTED.md has the numbers).</summary>
    public IReadOnlyList<Person> PeopleA()
    {
        var m1 = M(1);
        var m2 = M(2);
        var midMonthHire = FirstWeekday(m2.AddDays(14), DayOfWeek.Monday);
        return
        [
            new("hrm2", 0, "Hala", "Alex", "هالة", "الإسكندراني", "HRManager", 2, "Human Resources", "HR Officer", m1.AddYears(-3), 18000m, null,
                "active", "the Alexandria branch: its employees, attendance, requests, payroll"),
            new("hrs", 0, "Hany", "Specialist", "هاني", "الأخصائي", "HRSpecialist", 1, "Human Resources", "HR Officer", m1.AddYears(-2), 12000m, null,
                "active", "head-office employees and requests, no salaries (D-08)"),
            new("dm1", 0, "Dina", "Sales", "دينا", "المبيعات", "DepartmentManager", 1, "Sales", "Manager", m1.AddYears(-4), 20000m, null,
                "active", "her team's requests and attendance (cases 1-5, 7-9)"),
            new("dm2", 0, "Karim", "Tech", "كريم", "التقنية", "DepartmentManager", 2, "Technology", "Manager", m1.AddYears(-4), 22000m, null,
                "active", "his team: cases 6, 10 (cross-branch, D-12), 11, 12"),

            new("e01", 1, "Adam", "Steady", "آدم", "الملتزم", "Employee", 1, "Sales", "Accountant", m1.AddYears(-2), 10000m, "dm1",
                "case 1: full attendance, simple salary (the reference)", "full attendance, payslips paid for M1 and M2, M3 open"),
            new("e02", 2, "Basma", "Late", "بسمة", "المتأخرة", "Employee", 1, "Sales", "Accountant", m1.AddYears(-2), 9000m, "dm1",
                "case 2: late 40 minutes on working days 1, 5, 9, 13, 17, 21 of each month; lateness deducted (D-13)", "late arrivals and a lateness deduction line"),
            new("e03", 3, "Chadi", "Absent", "شادي", "الغايب", "Employee", 1, "Sales", "Accountant", m1.AddYears(-3), 8000m, "dm1",
                "case 3: absent without permission on working days 8 and 9 of each month", "2 absences a month and an absence deduction"),
            new("e04", 4, "Doaa", "Vacation", "دعاء", "الإجازة", "Employee", 1, "Sales", "Accountant", m1.AddYears(-4), 11000m, "dm1",
                "case 4: approved annual leave on M2 working days 11-15; 2026 balance 21 -> 16", "leave approved, balance 16, no deduction"),
            new("e05", 5, "Ehab", "Requests", "إيهاب", "الطلبات", "Employee", 1, "Sales", "Accountant", m1.AddYears(-2), 7500m, "dm1",
                "case 5: a rejected leave, a pending leave and a cancelled leave; worked every day", "one rejected, one pending, one cancelled leave"),
            new("e06", 6, "Farah", "Overtime", "فرح", "الإضافي", "Employee", 2, "Technology", "Engineer", m1.AddYears(-2), 9600m, "dm2",
                "case 6: approved overtime 3h (M2 working day 9) and 2h (M3 working day 7), one rejected", "overtime lines on M2 and M3"),
            new("e07", 7, "Gamal", "Loan", "جمال", "السلفة", "Employee", 1, "Finance", "Accountant", m1.AddYears(-3), 8500m, "dm1",
                "case 7: loan 6,000 in 3 installments of 2,000 from M2; forgot to check out on M2 working day 17 (corrected)", "loan installments on M2 and M3"),
            new("e08", 8, "Hoda", "Newcomer", "هدى", "الجديدة", "Employee", 1, "Finance", "Accountant", midMonthHire, 12000m, "dm1",
                $"case 8: hired mid-month on {midMonthHire:yyyy-MM-dd}", "a prorated first payslip"),
            new("e09", 9, "Islam", "Leaver", "إسلام", "المستقيل", "Employee", 1, "Finance", "Accountant", m1.AddYears(-5).AddMonths(3), 10000m, "dm1",
                "case 9: resigned, last working day M3-15; final settlement paid; account locked (D-19)", "cannot sign in after the settlement"),
            new("e10", 10, "Jana", "Senior", "جنى", "الأولى", "Employee", 1, "Finance", "Senior Specialist", m1.AddYears(-6), 55000m, "dm2",
                "case 10: high salary with allowances and a fixed deduction (top tax bands, insurance at the maximum)", "high tax and capped insurance")
            {
                Allowances = [Allowance("Housing", "بدل سكن", 10000m, true, true), Allowance("Transport", "بدل انتقال", 2000m, false, false)],
                Deductions = [Deduction("Medical insurance", "تأمين طبي", 500m)]
            },
            new("e11", 11, "Kamal", "Night", "كمال", "الليلي", "Employee", 2, "Technology", "Engineer", m1.AddYears(-2), 9000m, "dm2",
                "case 11: night shift 22:00-06:00, Sunday to Thursday nights", "night punches that cross midnight"),
            new("e12", 12, "Lamia", "NoPayroll", "لمياء", "بدون-مرتب", "Employee", 1, "Technology", "Engineer", m1.AddYears(-1), null, "dm2",
                "case 12: added by the HR specialist without salary or account (BUG-02), account given by the HR manager; no salary, no bank; attendance entered by HR", "empty payroll states")
            { BankAccount = false },
            new("e13", 13, "Mona", "Away", "منى", "الغايبة", "Employee", 1, "Sales", "Accountant", m1.AddYears(-2), 15000m, "dm1",
                "case 13: worked M1 and M2, absent without permission on every M3 working day (QA sheet API-045)", "a whole month of absence and a payslip with nothing to pay"),
            new("e14", 14, "Nader", "Dismissed", "نادر", "المفصول", "Employee", 1, "Sales", "Accountant", m1.AddYears(-3), 9000m, "dm1",
                "case 14: dismissed by HR on M3 working day 15 (status Terminated, no settlement yet); account closed (QA sheet API-057, D-19)", "cannot sign in, old token and refresh token refused"),
        ];
    }

    public IReadOnlyList<Person> PeopleB()
    {
        var m1 = M(1);
        return
        [
            new("mgr", 0, "Mostafa", "Boss", "مصطفى", "المدير", "DepartmentManager", 1, "Operations", "Manager", m1.AddYears(-3), 15000m, null,
                "active", "company B team only"),
            new("b1", 1, "Nader", "One", "نادر", "الأول", "Employee", 1, "Operations", "Staff", m1.AddYears(-1), 6000m, "mgr", "company B employee", "own data only"),
            new("b2", 2, "Omnia", "Two", "أمنية", "التانية", "Employee", 1, "Operations", "Staff", m1.AddYears(-1), 7000m, "mgr", "company B employee, pending leave", "own data only"),
            new("b3", 3, "Pola", "Three", "بولا", "التالت", "Employee", 1, "Operations", "Staff", m1.AddYears(-1), 8000m, "mgr", "company B employee", "own data only"),
        ];
    }

    private async Task CreatePeopleAAsync()
    {
        var oa = _a.Users["oa"];
        await LoadLookupsAsync(oa);
        var n = 0;
        foreach (var p in PeopleA())
        {
            // The HR of the person's branch adds them; before the Alexandria HR manager exists, the admin does.
            // Case 12 has no salary: the HR specialist adds it (BUG-02), and the HR manager then gives it an account.
            var creator = p.Key == "e12" ? _a.Users["hrs"]
                : p.Branch == 1 ? _a.Users["hrm1"] : _a.Users.GetValueOrDefault("hrm2") ?? oa;
            await CreatePersonAsync(_a, p, creator, ++n);
        }

        await api.PostAsync($"Departments/{_a.Departments["Sales"]}/manager", oa,
            new { departmentId = _a.Departments["Sales"], employeeId = _a.Users["dm1"].EmployeeId }, "Sales manager");
        await api.PostAsync($"Departments/{_a.Departments["Technology"]}/manager", oa,
            new { departmentId = _a.Departments["Technology"], employeeId = _a.Users["dm2"].EmployeeId }, "Technology manager");

        // Case 11 works nights (D-14: the employee's own schedule).
        var night = _a.Users["e11"];
        await api.PutAsync($"Employees/{night.EmployeeId}/attendance", _a.Users["hrm2"], new
        {
            employeeId = night.EmployeeId, isActive = true, startTime = "22:00", endTime = "06:00",
            workDays = new[] { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday" }, gracePeriodLateMinutes = 15, gracePeriodEarlyLeaveMinutes = 0
        }, "night shift schedule");
    }

    private async Task CreatePeopleBAsync()
    {
        var oa = _b.Users["oa"];
        await ConfigureAttendanceAsync(_b, oa, [(LatB1, LonB1, "Company B door")]);
        await api.PutAsync($"Organizations/{_b.Id}/payroll-settings", oa,
            new { cycleType = 1, deductAbsence = true, deductLateness = false, notes = "Seed" }, "B payroll settings");
        var n = 100;
        foreach (var p in PeopleB())
            await CreatePersonAsync(_b, p, _b.Users["hrm"], ++n);
    }

    private async Task CreatePersonAsync(Company c, Person p, Session creator, int n)
    {
        var form = new Dictionary<string, object?>
        {
            ["PersonalInfo.FirstNameAr"] = p.FirstAr, ["PersonalInfo.LastNameAr"] = p.LastAr,
            ["PersonalInfo.FirstNameEn"] = p.FirstEn, ["PersonalInfo.LastNameEn"] = p.LastEn,
            // 14 digits: century 2, birth date 1990-05-05, governorate 01, serial n, check digit 1.
            ["PersonalInfo.NationalId"] = $"2900505{(c == _a ? "01" : "02")}{n:D4}1",
            ["PersonalInfo.DateOfBirth"] = "1990-05-05",
            ["PersonalInfo.GenderId"] = _lookup[n % 2 == 0 ? "genders:Female" : "genders:Male"],
            ["PersonalInfo.MaritalStatusId"] = _lookup["marital-statuses:Single"],
            ["PersonalInfo.Email"] = p.Email(c.Code),
            ["PersonalInfo.PhoneNumber"] = $"02{n:D8}", ["PersonalInfo.MobileNumber"] = $"010{n:D8}",
            ["PersonalInfo.AddressAr"] = p.Branch == 1 ? "القاهرة" : "الإسكندرية", ["PersonalInfo.AddressEn"] = p.Branch == 1 ? "Cairo" : "Alexandria",
            ["PersonalInfo.City"] = p.Branch == 1 ? "Cairo" : "Alexandria", ["PersonalInfo.Country"] = "Egypt",
            ["JobInfo.DepartmentId"] = c.Departments[p.Department], ["JobInfo.JobTitleId"] = c.Jobs[p.Job],
            ["JobInfo.BranchId"] = c.Branches[p.Branch - 1], ["JobInfo.ContractTypeId"] = _lookup["contract-types:Permanent"],
            ["JobInfo.HiringDate"] = p.Hire, ["JobInfo.ProbationPeriodMonths"] = 0, ["JobInfo.RoleId"] = creator.Role == "HRSpecialist" ? null : _lookup["roles:" + p.Role],
            ["JobInfo.DirectManagerId"] = p.Manager is null ? null : c.Users[p.Manager].EmployeeId,
            ["Attendance.IsEmpty"] = true,
        };
        if (p.Basic is { } basic)
        {
            form["Payroll.BasicSalary"] = basic;
            form["Payroll.EffectiveDate"] = p.Hire;
            form["Payroll.Currency"] = "EGP";
            form["Payroll.IncludeSocialInsurance"] = true;
            form["Payroll.SocialInsuranceEmployeeRate"] = 11m;
            form["Payroll.SocialInsuranceEmployerRate"] = 18.75m;
            form["Payroll.PaymentMethod"] = p.BankAccount ? "BankTransfer" : "Cash";
            if (p.BankAccount)
            {
                form["Payroll.BankInfo.BankName"] = "National Bank of Egypt";
                form["Payroll.BankInfo.BankBranch"] = p.Branch == 1 ? "Cairo" : "Alexandria";
                form["Payroll.BankInfo.AccountNumber"] = $"1003{n:D8}";
                form["Payroll.BankInfo.AccountName"] = $"{p.FirstEn} {p.LastEn}";
                form["Payroll.BankInfo.Iban"] = $"EG3800030001000{n:D12}";
            }
            for (var i = 0; i < p.Allowances.Count; i++)
                foreach (var (k, v) in p.Allowances[i]) form[$"Payroll.Allowances[{i}].{k}"] = v;
            for (var i = 0; i < p.Deductions.Count; i++)
                foreach (var (k, v) in p.Deductions[i]) form[$"Payroll.Deductions[{i}].{k}"] = v;
        }

        var created = await api.PostFormAsync("Employees/full", creator, form, $"create {c.Code}/{p.Key}");
        var temporary = created?["temporaryPassword"]?.GetValue<string>();
        if (creator.Role == "HRSpecialist")
        {
            // BUG-02: no account yet; the branch HR manager gives the role from the job tab (D-10 one-time password).
            if (!string.IsNullOrEmpty(temporary)) throw new SeedFailure($"{p.Key}: an HR specialist must not create accounts");
            var employeeId = G(created, "id");
            var manager = c.Users[p.Branch == 1 ? "hrm1" : "hrm2"];
            var updated = await api.PutAsync($"Employees/{employeeId}/job-info", manager, new
            {
                employeeId, departmentId = c.Departments[p.Department], jobTitleId = c.Jobs[p.Job],
                directManagerId = p.Manager is null ? (Guid?)null : c.Users[p.Manager].EmployeeId,
                branchId = c.Branches[p.Branch - 1], contractTypeId = _lookup["contract-types:Permanent"],
                hiringDate = p.Hire.ToString("yyyy-MM-dd") + "T00:00:00", probationPeriodMonths = 0, roleId = _lookup["roles:" + p.Role]
            }, $"{p.Key} account by HR manager");
            temporary = S(updated, "temporaryPassword");
            if (created!["userName"] is null && updated?["userName"] is { } un) created["userName"] = un.DeepClone();
        }
        temporary ??= S(created, "temporaryPassword");
        var username = created!["userName"]?.GetValue<string>() ?? p.Email(c.Code);

        // First sign-in with the one-time password (D-10), then the person's own password.
        var session = new Session { Key = p.Key, Username = username, Password = temporary, Role = p.Role, State = p.State, Sees = p.Sees };
        var first = await api.LoginAsync(session);
        if (first["mustChangePassword"]?.GetValue<bool>() != true)
            throw new SeedFailure($"{p.Key}: a new account must be asked to change its temporary password (D-10)");
        await api.PostAsync("Users/me/change-password", session, new { currentPassword = temporary, newPassword = p.Password }, $"{p.Key} change password");
        session.Password = p.Password;
        await api.LoginAsync(session);
        session.EmployeeId ??= G(created, "id");
        c.Users[p.Key] = session;
        c.People[p.Key] = p;
    }
}
