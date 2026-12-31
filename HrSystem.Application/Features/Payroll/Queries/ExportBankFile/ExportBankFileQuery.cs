using ClosedXML.Excel;
using ErrorOr;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Payroll.Queries.ExportBankFile;

public record ExportBankFileQuery(
    int Month,
    int Year,
    Guid? ProfileId
) : IRequest<ErrorOr<GenericResponse<BankFileExportDto>>>;

public class BankFileExportDto
{
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    public byte[] FileContent { get; set; } = Array.Empty<byte>();
    public int TotalRecords { get; set; }
    public decimal TotalAmount { get; set; }
    public string CycleName { get; set; } = string.Empty;

    /// <summary>PAY-23: unpaid payslips of the period that are not in the file, and why.</summary>
    public List<BankFileExclusionDto> Excluded { get; set; } = new();
}

public class BankFileExclusionDto
{
    public Guid PayslipId { get; set; }
    public string EmployeeCode { get; set; } = string.Empty;
    public string EmployeeName { get; set; } = string.Empty;
    public decimal NetSalary { get; set; }

    /// <summary>Cash | NoAccount | NonPositiveNet</summary>
    public string Reason { get; set; } = string.Empty;
}

/// <summary>
/// Bank salary file. SEC-24 / PAY-24: always built from scratch with ClosedXML. An uploaded template is never
/// opened here, so no formula, link or extra sheet from it can end up in the file finance sends to the bank.
/// PAY-23: only bank payments with an account and a positive net are written; the rest come back as exclusions.
/// The bank details come from the payslip snapshot (taken at generation), not from the employee's current salary.
/// </summary>
public class ExportBankFileQueryHandler
    : IRequestHandler<ExportBankFileQuery, ErrorOr<GenericResponse<BankFileExportDto>>>
{
    public const string ReasonCash = "Cash";
    public const string ReasonNoAccount = "NoAccount";
    public const string ReasonNonPositiveNet = "NonPositiveNet";

    private readonly ApplicationDbContext _context;

    public ExportBankFileQueryHandler(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ErrorOr<GenericResponse<BankFileExportDto>>> Handle(
        ExportBankFileQuery request,
        CancellationToken cancellationToken)
    {
        if (request.Month < 1 || request.Month > 12)
            return Error.Validation(description: "Month must be between 1 and 12.");
        if (request.Year < 2000 || request.Year > 2100)
            return Error.Validation(description: "Invalid year.");

        Domain.Entities.Payroll.BankExportProfile? profile;
        if (request.ProfileId.HasValue)
        {
            profile = await _context.BankExportProfiles
                .FirstOrDefaultAsync(b => b.Id == request.ProfileId.Value && !b.IsDeleted, cancellationToken);
        }
        else
        {
            profile = await _context.BankExportProfiles
                .Where(b => !b.IsDeleted && b.IsDefault)
                .OrderBy(b => b.CreatedDate)
                .FirstOrDefaultAsync(cancellationToken);
        }

        if (profile == null)
            return Error.NotFound(description: "No bank export profile found. Please create a bank export profile first.");

        var isSuperOrOrgAdmin = CurrentUser.Roles?.Contains(RoleNames.SuperAdmin) == true
            || CurrentUser.Roles?.Contains(RoleNames.OrganizationAdmin) == true;
        var branchId = isSuperOrOrgAdmin ? (Guid?)null : CurrentUser.BranchId;

        // A month may hold several cycles (weekly / bi-weekly pay periods); export all unpaid payslips of the month.
        var cycles = await _context.PayrollCycles
            .Where(c => c.Month == request.Month && c.Year == request.Year)
            .OrderBy(c => c.PeriodStartDate)
            .ToListAsync(cancellationToken);

        if (cycles.Count == 0)
            return Error.NotFound(description: $"No payroll cycle found for {request.Month}/{request.Year}.");

        var cycleIds = cycles.Select(c => c.Id).ToList();
        var cycleName = cycles.Count == 1
            ? cycles[0].CycleName
            : new DateTime(request.Year, request.Month, 1).ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);

        var query = _context.Payslips
            .Include(p => p.Employee)
                .ThenInclude(e => e.Salaries)
            .Where(p => !p.IsDeleted
                && cycleIds.Contains(p.PayrollCycleId)
                && !p.IsPaid);

        if (branchId.HasValue)
            query = query.Where(p => p.BranchId == branchId.Value); // PAY-26: where the payslip was earned

        var payslips = await query
            .Include(p => p.PayrollCycle)
            .OrderBy(p => p.Employee.EmployeeCode)
            .ThenBy(p => p.PayrollCycle.PeriodStartDate)
            .ToListAsync(cancellationToken);

        if (payslips.Count == 0)
            return Error.NotFound(description: "No unpaid payslips found for this period.");

        var rows = new List<EmployeePaymentRow>();
        var excluded = new List<BankFileExclusionDto>();
        foreach (var p in payslips)
        {
            var bank = BankDetailsFor(p);
            var name = p.Employee.FullNameEn ?? p.Employee.FullNameAr ?? "";

            string? reason = null;
            if (!IsBankPayment(bank.PaymentMethod))
                reason = ReasonCash;
            else if (string.IsNullOrWhiteSpace(bank.AccountNumber))
                reason = ReasonNoAccount;
            else if (p.NetSalary <= 0)
                reason = ReasonNonPositiveNet;

            if (reason != null)
            {
                excluded.Add(new BankFileExclusionDto
                {
                    PayslipId = p.Id,
                    EmployeeCode = p.Employee.EmployeeCode,
                    EmployeeName = name,
                    NetSalary = p.NetSalary,
                    Reason = reason
                });
                continue;
            }

            rows.Add(new EmployeePaymentRow
            {
                BicCode = bank.SwiftCode ?? profile.BicCode ?? "",
                AccountNumber = bank.AccountNumber!.Trim(),
                AccountName = name,
                CreditAmount = p.NetSalary
            });
        }

        if (rows.Count == 0)
            return Error.Validation("BankFile.NothingToExport",
                $"None of the {payslips.Count} unpaid payslips can be paid by bank (cash, no account, or net is not positive).");

        var totalAmount = rows.Sum(r => r.CreditAmount);
        var fileDate = new DateTime(request.Year, request.Month, DateTime.DaysInMonth(request.Year, request.Month))
            .ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);

        var dto = new BankFileExportDto
        {
            FileName = $"{SafeFileToken(profile.BankName, "BANK")}_Payroll_{SafeFileToken(cycleName, "Period")}_{DateTime.UtcNow:yyyyMMddHHmmss}.xlsx",
            FileContent = BuildWorkbook(profile, rows, fileDate, totalAmount),
            TotalRecords = rows.Count,
            TotalAmount = totalAmount,
            CycleName = cycleName,
            Excluded = excluded
        };

        var message = excluded.Count == 0
            ? "Bank file generated successfully."
            : $"Bank file generated with {rows.Count} payments; {excluded.Count} payslips were left out.";
        return GenericResponse<BankFileExportDto>.SuccessResult(dto, message);
    }

    /// <summary>A missing method counts as bank (the field is optional); anything that is not a bank method is cash.</summary>
    public static bool IsBankPayment(string? paymentMethod) =>
        string.IsNullOrWhiteSpace(paymentMethod)
        || paymentMethod.Contains("bank", StringComparison.OrdinalIgnoreCase)
        || paymentMethod.Contains("transfer", StringComparison.OrdinalIgnoreCase);

    private static (string? PaymentMethod, string? AccountNumber, string? SwiftCode) BankDetailsFor(
        Domain.Entities.Payroll.Payslip p)
    {
        var hasSnapshot = p.PaymentMethod != null || p.BankAccountNumber != null || p.BankIban != null;
        if (hasSnapshot)
            return (p.PaymentMethod, NonEmpty(p.BankAccountNumber) ?? NonEmpty(p.BankIban), NonEmpty(p.BankSwiftCode));

        // Payslips generated before the P7 snapshot existed: fall back to the salary that was current then.
        var salary = p.Employee.Salaries
            .Where(s => !s.IsDeleted && s.EffectiveDate.Date <= p.PayrollCycle.PeriodEndDate.Date)
            .OrderByDescending(s => s.EffectiveDate)
            .FirstOrDefault()
            ?? p.Employee.Salaries.Where(s => s.IsCurrent && !s.IsDeleted).FirstOrDefault();
        return (salary?.PaymentMethod,
            NonEmpty(salary?.BankAccountNumber) ?? NonEmpty(salary?.BankIban),
            NonEmpty(salary?.BankSwiftCode));
    }

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static string SafeFileToken(string? value, string fallback)
    {
        var token = new string((value ?? "").Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == ' ').ToArray())
            .Trim().Replace(' ', '_');
        return token.Length == 0 ? fallback : token;
    }

    /// <summary>
    /// CIB-style layout: row 1 headers, row 2 the company debit, then one credit row per employee and a summary row.
    /// Every cell is a plain value (no formulas), and every text cell is written as text.
    /// </summary>
    private static byte[] BuildWorkbook(
        Domain.Entities.Payroll.BankExportProfile profile,
        List<EmployeePaymentRow> employees,
        string fileDate,
        decimal totalAmount)
    {
        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("Payroll");

        var headers = new[] { "File_Date", "Value_Date", "Narrative", "Currency", "Creditor_BIC_Code", "Account_Number", "Account_Name", "Debit_Amount", "Credit_Amount" };
        for (int i = 0; i < headers.Length; i++)
        {
            var cell = ws.Cell(1, i + 1);
            cell.Value = headers[i];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#4472C4");
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        }

        Text(ws.Cell(2, 1), fileDate);
        Text(ws.Cell(2, 2), fileDate);
        Text(ws.Cell(2, 3), profile.Narrative);
        Text(ws.Cell(2, 4), profile.Currency.ToLowerInvariant());
        Text(ws.Cell(2, 6), profile.CompanyAccountNumber);
        Text(ws.Cell(2, 7), profile.CompanyAccountName);
        Money(ws.Cell(2, 8), totalAmount);
        ws.Range(2, 1, 2, 9).Style.Fill.BackgroundColor = XLColor.FromHtml("#D9E2F3");
        ws.Range(2, 1, 2, 9).Style.Font.Bold = true;

        for (int i = 0; i < employees.Count; i++)
        {
            int row = i + 3;
            var emp = employees[i];
            Text(ws.Cell(row, 5), emp.BicCode);
            Text(ws.Cell(row, 6), emp.AccountNumber);
            Text(ws.Cell(row, 7), emp.AccountName);
            Money(ws.Cell(row, 9), emp.CreditAmount);

            if (i % 2 == 1)
                ws.Range(row, 1, row, 9).Style.Fill.BackgroundColor = XLColor.FromHtml("#F2F2F2");
        }

        int summaryRow = employees.Count + 3;
        ws.Cell(summaryRow, 7).Value = employees.Count;
        Money(ws.Cell(summaryRow, 8), totalAmount);
        Money(ws.Cell(summaryRow, 9), employees.Sum(e => e.CreditAmount));
        ws.Range(summaryRow, 1, summaryRow, 9).Style.Font.Bold = true;
        ws.Range(summaryRow, 1, summaryRow, 9).Style.Border.TopBorder = XLBorderStyleValues.Thin;

        var widths = new double[] { 14, 14, 14, 10, 18, 20, 25, 16, 16 };
        for (int c = 0; c < widths.Length; c++)
            ws.Column(c + 1).Width = widths[c];

        var dataRange = ws.Range(1, 1, summaryRow, 9);
        dataRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        dataRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static void Text(IXLCell cell, string? value)
    {
        cell.Style.NumberFormat.Format = "@";
        cell.SetValue(value ?? "");
    }

    private static void Money(IXLCell cell, decimal value)
    {
        cell.Value = value;
        cell.Style.NumberFormat.Format = "#,##0.00";
    }

    private class EmployeePaymentRow
    {
        public string BicCode { get; set; } = string.Empty;
        public string AccountNumber { get; set; } = string.Empty;
        public string AccountName { get; set; } = string.Empty;
        public decimal CreditAmount { get; set; }
    }
}
