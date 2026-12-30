namespace HrSystem.Application.Features.Employees.Queries.GetEmployeeById;

public record EmployeeDto
{
    public Guid Id { get; init; }

    /// <summary>
    /// Set only in the response of the call that created the employee's account: the temporary password,
    /// shown once to HR (D-10). The user must change it at the first login (SEC-21). Never stored or read back.
    /// </summary>
    public string? TemporaryPassword { get; init; }
    public string EmployeeCode { get; init; } = string.Empty;
    public string FirstNameAr { get; init; } = string.Empty;
    public string LastNameAr { get; init; } = string.Empty;
    public string FirstNameEn { get; init; } = string.Empty;
    public string LastNameEn { get; init; } = string.Empty;
    public string FullNameAr { get; init; } = string.Empty;
    public string FullNameEn { get; init; } = string.Empty;
    public string NationalId { get; init; } = string.Empty;
    public string? PassportNumber { get; init; }
    public DateTime DateOfBirth { get; init; }
    public Guid GenderId { get; init; }
    public string? GenderNameEn { get; init; }
    public string? GenderNameAr { get; init; }
    public Guid MaritalStatusId { get; init; }
    public string? MaritalStatusNameEn { get; init; }
    public string? MaritalStatusNameAr { get; init; }
    public string Email { get; init; } = string.Empty;
    public string PhoneNumber { get; init; } = string.Empty;
    public string? MobileNumber { get; init; }
    public string AddressAr { get; init; } = string.Empty;
    public string? AddressEn { get; init; }
    public string? City { get; init; }
    public string? Country { get; init; }
    public string? Nationality { get; init; }
    public Guid? DepartmentId { get; init; }
    public string DepartmentNameEn { get; init; } = string.Empty;
    public string DepartmentNameAr { get; init; } = string.Empty;
    public Guid? JobTitleId { get; init; }
    public string JobTitleEn { get; init; } = string.Empty;
    public string JobTitleAr { get; init; } = string.Empty;
    public Guid? DirectManagerId { get; init; }
    public string? DirectManagerName { get; init; }
    public Guid? BranchId { get; init; }
    public string? BranchName { get; init; }
    public Guid? ContractTypeId { get; init; }
    public string? ContractTypeNameEn { get; init; }
    public string? ContractTypeNameAr { get; init; }
    public Guid StatusId { get; init; }
    public string? StatusNameEn { get; init; }
    public string? StatusNameAr { get; init; }
    public DateTime? HiringDate { get; init; }
    public DateTime? ProbationEndDate { get; init; }
    public int? ProbationPeriodMonths { get; init; }
    public DateTime? TerminationDate { get; init; }
    public string? TerminationReason { get; init; }
    public string? ProfilePictureUrl { get; init; }
    public DateTime CreatedDate { get; init; }
}
