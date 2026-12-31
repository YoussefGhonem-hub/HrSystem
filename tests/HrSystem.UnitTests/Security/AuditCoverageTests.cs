using FluentAssertions;
using HrSystem.Infrustructure.Persistence;
using Xunit;

namespace HrSystem.UnitTests.Security;

/// <summary>P9 (STR-06): the entities an auditor needs are in the audit trail.</summary>
public sealed class AuditCoverageTests
{
    public static TheoryData<Type> RequiredTypes => new()
    {
        typeof(HrSystem.Domain.Entities.Payroll.Payslip),
        typeof(HrSystem.Domain.Entities.Payroll.PayrollCycle),
        typeof(HrSystem.Domain.Entities.Payroll.Salary),
        typeof(HrSystem.Domain.Entities.Payroll.Loan),
        typeof(HrSystem.Domain.Entities.Requests.EmployeeRequest),
        typeof(HrSystem.Domain.Entities.Leave.EmployeeLeaveBalance),
        typeof(HrSystem.Domain.Entities.Account.ApplicationUser),
        typeof(HrSystem.Domain.Entities.Lifecycle.EmployeeAsset),
        typeof(HrSystem.Domain.Entities.Performance.Goal),
        typeof(HrSystem.Domain.Entities.Performance.KPI),
        typeof(HrSystem.Domain.Entities.Employee.Employee),
        typeof(HrSystem.Domain.Entities.Employee.Department),
    };

    [Theory]
    [MemberData(nameof(RequiredTypes))]
    public void Audit_Row_Written_For_Each_Audited_Entity(Type type) =>
        AuditTrailCollector.IsAudited(type).Should().BeTrue($"{type.Name} must be audited");
}
