using HrSystem.Application.Features.Employees.Queries.GetEmployeeById;
using HrSystem.Infrustructure.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Linq;

namespace HrSystem.Application.Features.Employees.Commands.CreateEmployee;

internal static class EmployeeCommandHelper
{
    private const string EmployeeCodePrefix = "EMP-";

    public static async Task<EmployeeDto> BuildEmployeeDtoAsync(
        ApplicationDbContext context,
        Guid employeeId,
        CancellationToken cancellationToken)
    {
        var employee = await context.Employees
            .Include(e => e.Department)
            .Include(e => e.JobTitle)
            .Include(e => e.DirectManager)
            .Include(e => e.Branch)
            .Include(e => e.Gender)
            .Include(e => e.MaritalStatus)
            .Include(e => e.ContractType)
            .Include(e => e.Status)
            .FirstAsync(e => e.Id == employeeId, cancellationToken);

        return new EmployeeDto
        {
            Id = employee.Id,
            EmployeeCode = employee.EmployeeCode,
            FirstNameAr = employee.FirstNameAr,
            LastNameAr = employee.LastNameAr,
            FirstNameEn = employee.FirstNameEn,
            LastNameEn = employee.LastNameEn,
            FullNameAr = employee.FullNameAr,
            FullNameEn = employee.FullNameEn,
            NationalId = employee.NationalId,
            PassportNumber = employee.PassportNumber,
            DateOfBirth = employee.DateOfBirth,
            GenderId = employee.GenderId,
            GenderNameEn = employee.Gender?.NameEn,
            GenderNameAr = employee.Gender?.NameAr,
            MaritalStatusId = employee.MaritalStatusId,
            MaritalStatusNameEn = employee.MaritalStatus?.NameEn,
            MaritalStatusNameAr = employee.MaritalStatus?.NameAr,
            Email = employee.Email,
            PhoneNumber = employee.PhoneNumber,
            MobileNumber = employee.MobileNumber,
            AddressAr = employee.AddressAr,
            AddressEn = employee.AddressEn,
            City = employee.City,
            Country = employee.Country,
            DepartmentId = employee.DepartmentId,
            DepartmentNameEn = employee.Department?.NameEn ?? string.Empty,
            DepartmentNameAr = employee.Department?.NameAr ?? string.Empty,
            JobTitleId = employee.JobTitleId,
            JobTitleEn = employee.JobTitle?.TitleEn ?? string.Empty,
            JobTitleAr = employee.JobTitle?.TitleAr ?? string.Empty,
            DirectManagerId = employee.DirectManagerId,
            DirectManagerName = employee.DirectManager?.FullNameEn,
            BranchId = employee.BranchId,
            BranchName = employee.Branch?.NameEn,
            ContractTypeId = employee.ContractTypeId,
            ContractTypeNameEn = employee.ContractType?.NameEn,
            ContractTypeNameAr = employee.ContractType?.NameAr,
            HiringDate = employee.HiringDate,
            ProbationPeriodMonths = employee.ProbationPeriodMonths,
            ProbationEndDate = employee.ProbationEndDate,
            StatusId = employee.StatusId,
            StatusNameEn = employee.Status?.NameEn,
            StatusNameAr = employee.Status?.NameAr,
            CreatedDate = employee.CreatedDate.DateTime
        };
    }

    /// <summary>
    /// The next EMP-#### code of the organization (MT-08): numbered per tenant by an atomic counter, so
    /// concurrent creations never get the same code. The counter starts after the highest code the
    /// organization already has.
    /// </summary>
    public static async Task<string> GenerateEmployeeCodeAsync(
        ApplicationDbContext context,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        var next = await TenantSequences.NextAsync(context, tenantId, TenantSequences.EmployeeCode, async () =>
        {
            var codes = await context.Employees
                .AsNoTracking()
                .Where(e => e.TenantId == tenantId && e.EmployeeCode.StartsWith(EmployeeCodePrefix))
                .Select(e => e.EmployeeCode)
                .ToListAsync(cancellationToken);

            return codes
                .Select(code => int.TryParse(code[EmployeeCodePrefix.Length..], out var n) ? n : 0)
                .DefaultIfEmpty(0)
                .Max();
        }, cancellationToken);

        return $"{EmployeeCodePrefix}{next:D4}";
    }
}
