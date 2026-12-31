using FluentAssertions;
using HrSystem.Application.Features.LeaveBalances;

namespace HrSystem.UnitTests.Leave;

/// <summary>REQ-21: a year's allocation is prorated by the hiring date, in half days.</summary>
public sealed class LeaveEntitlementAllocationTests
{
    [Theory]
    [InlineData(21, null, 21)]           // no hiring date: full year
    [InlineData(21, "2025-03-10", 21)]   // hired in an earlier year
    [InlineData(21, "2027-01-15", 21)]   // hired in January: 12 months
    [InlineData(21, "2027-11-01", 3.5)]  // November: 2 months = 3.5
    [InlineData(21, "2027-12-31", 1.5)]  // December: 1 month = 1.75, rounded down to 1.5
    [InlineData(14, "2027-07-01", 7)]    // July: 6 months
    [InlineData(21, "2028-02-01", 0)]    // hired after the year
    [InlineData(0, null, 0)]
    public void Allocation_Is_Prorated_By_Months_Left(int maxDays, string? hired, double expected)
    {
        var hiringDate = hired is null ? (DateTime?)null : DateTime.Parse(hired);

        LeaveEntitlement.Allocation(maxDays, hiringDate, 2027).Should().Be((decimal)expected);
    }
}
