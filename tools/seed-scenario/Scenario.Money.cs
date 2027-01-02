using System.Text.Json.Nodes;

namespace HrSystem.SeedScenario;

public sealed partial class Scenario
{
    private readonly Dictionary<string, Guid> _assets = [];
    private readonly List<object> _payrollFacts = [];

    /// <summary>Balances for the scenario's first year: HR enters them for existing staff (the account was created this year).</summary>
    private async Task LeaveBalancesAsync()
    {
        // Request and leave types are per company (D-02): read them once, as the employees see them.
        await LoadRequestTypesAsync(_a, "e01");
        await LoadRequestTypesAsync(_b, "b1");

        var year = M(1).Year;
        foreach (var p in PeopleA())
        {
            // Nobody edits their own HR record: the admin enters the Alexandria HR manager's balance.
            var hr = p.Key == "hrm2" ? _a.Users["oa"] : p.Branch == 1 ? _a.Users["hrm1"] : _a.Users["hrm2"];
            var days = p.Key == "e08" ? 3 : 21; // case 8 joined in M2: HR gives 3 days for the rest of the year
            await api.PostAsync($"LeaveBalances/{_a.Users[p.Key].EmployeeId}", hr, new
            {
                year,
                allocations = new[] { new { vacationTypeId = Type("vacation", "Annual"), allocatedDays = days, carryOverDays = 0, manualAdjustmentDays = 0, notes = "Seed: opening balance" } }
            }, $"{p.Key} {year} leave balance");
        }
        _facts["leaveBalanceOpening"] = $"{year}: 21 annual days each, staff included (case 8: 3)";
    }

    private async Task AssetsAsync()
    {
        var hr = _a.Users["hrm1"];
        foreach (var (key, type, name, serial, value) in new[]
                 {
                     ("e01", "Laptop", "Dell Latitude 5440", "SEED-LT-001", 35000m),
                     ("e07", "Mobile", "Samsung A55", "SEED-MB-002", 18000m),
                     ("e09", "Laptop", "Lenovo ThinkPad E14", "SEED-LT-003", 30000m)
                 })
        {
            var created = await api.PostFormAsync("EmployeeAssets", hr, new Dictionary<string, object?>
            {
                ["EmployeeId"] = _a.Users[key].EmployeeId, ["AssetType"] = type, ["AssetName"] = name, ["SerialNumber"] = serial,
                ["Model"] = name, ["Description"] = "Seed asset", ["AssignedDate"] = M(1).AddDays(-30), ["Value"] = value, ["Condition"] = "Good"
            }, $"{key} asset");
            _assets[key] = G(created, "id");
        }
    }

    private void PlanMoneyAndLeaving()
    {
        var m2 = M(2);
        var m3 = M(3);
        var hr1 = _a.Users["hrm1"];
        var oa = _a.Users["oa"];

        // Case 7: a loan of 6,000 in 3 monthly installments from M2.
        On(m2, 9, 0, "case 7 loan", async () =>
        {
            var loan = await api.PostAsync("Loans", hr1, new
            {
                employeeId = _a.Users["e07"].EmployeeId, loanName = "Personal loan", totalAmount = 6000m, monthlyDeduction = 2000m,
                installmentMonths = 3, startDate = D(m2), isActive = true, notes = "Seed"
            }, "case 7 loan");
            _facts["loanE07"] = loan?["id"]?.GetValue<string>();
        });

        // Case 14: HR dismisses him at the end of his last working day (status Terminated from that day, D-19).
        On(LastWorkingDayE14, 18, 0, "case 14 dismissed", () => api.PostFormAsync($"Employees/{_a.Users["e14"].EmployeeId}/status-profile", hr1,
            new Dictionary<string, object?>
            {
                ["EmployeeId"] = _a.Users["e14"].EmployeeId, ["StatusId"] = "00000000-0000-0000-0008-000000000005",
                ["StatusReason"] = "Dismissed (seed)", ["StatusEffectiveDate"] = D(LastWorkingDayE14)
            }, "case 14 dismissal"));

        // Payroll: M1 paid on M2's first day, M2 paid on M3's first day, M3 generated on R and left open.
        On(m2, 10, 0, "payroll M1", () => RunPayrollAsync(_a, oa, M(1), pay: true));
        On(m3, 10, 0, "payroll M2", () => RunPayrollAsync(_a, oa, M(2), pay: true));

        // Case 9 leaves: the laptop comes back on the last day, then the final settlement (draft, approved, paid).
        var last = LastWorkingDayE09;
        On(last, 16, 0, "case 9 returns the laptop", () => api.MustAsync(HttpMethod.Put, $"EmployeeAssets/{_assets["e09"]}", hr1, Api.Form(new Dictionary<string, object?>
        {
            ["Id"] = _assets["e09"], ["AssetType"] = "Laptop", ["AssetName"] = "Lenovo ThinkPad E14", ["SerialNumber"] = "SEED-LT-003",
            ["Model"] = "Lenovo ThinkPad E14", ["Description"] = "Seed asset", ["AssignedDate"] = M(1).AddDays(-30),
            ["ReturnDate"] = last, ["IsReturned"] = true, ["Value"] = 30000m, ["Condition"] = "Good", ["ReturnNotes"] = "Returned on the last day"
        }), "case 9 asset return"));

        var settle = NextWorkingDay(last);
        On(settle, 10, 0, "case 9 final settlement", async () =>
        {
            var body = new { employeeId = _a.Users["e09"].EmployeeId, lastWorkingDate = D(last), reason = 1, assetDeductions = Array.Empty<object>(), notes = "Resignation (seed)" };
            _facts["settlementPreviewE09"] = await api.PostAsync("final-settlements/preview", hr1, body, "case 9 settlement preview");
            var draft = await api.PostAsync("final-settlements", hr1, body, "case 9 settlement draft");
            var id = G(draft, "id");
            await api.PostAsync($"final-settlements/{id}/approve", hr1, new { }, "case 9 settlement approve");
            _facts["settlementE09"] = id;
        });
        On(NextWorkingDay(settle), 10, 0, "case 9 settlement paid", () =>
            api.PostAsync($"final-settlements/{(Guid)_facts["settlementE09"]!}/mark-paid", hr1, new { }, "case 9 settlement paid"));

        On(_r, 12, 0, "payroll M3 (left open)", () => RunPayrollAsync(_a, oa, M(3), pay: false));
        On(_r, 12, 30, "company B payroll M3", () => RunPayrollAsync(_b, _b.Users["oa"], M(3), pay: false));
    }

    private async Task RunPayrollAsync(Company c, Session by, DateOnly month, bool pay)
    {
        await api.PostAsync("Payroll/generate-payslips", by, new { month = month.Month, year = month.Year, updateExisting = false }, $"{c.Code} generate {month:yyyy-MM}");
        var list = await api.GetAsync($"Payroll/payslips?month={month.Month}&year={month.Year}&pageNumber=1&pageSize=100", by, $"{c.Code} payslips {month:yyyy-MM}");
        var items = (list?["payslipsData"]?["items"] ?? list?["items"])?.AsArray() ?? throw new SeedFailure("payslip list shape: " + list?.ToJsonString());
        foreach (var p in items)
            _payrollFacts.Add(new { company = c.Code, month = month.ToString("yyyy-MM"), payslip = p?.DeepClone() });
        if (!pay) return;

        var bank = await api.SendAsync(HttpMethod.Get, $"Payroll/export-bank-file?month={month.Month}&year={month.Year}", by);
        if (bank.Status != 200) throw new SeedFailure($"{c.Code} bank file {month:yyyy-MM} -> {bank.Status} {bank.Json?.ToJsonString()}");
        await api.PostAsync("Payroll/mark-as-paid", by, new
        {
            month = month.Month, year = month.Year, payslipIds = items.Select(p => G(p, "id")).ToArray()
        }, $"{c.Code} mark {month:yyyy-MM} paid");
    }

    private Task PayrollAsync()
    {
        _facts["payslipsAtSeedTime"] = _payrollFacts;
        return Task.CompletedTask;
    }
}
