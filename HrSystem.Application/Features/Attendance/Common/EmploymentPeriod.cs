using ErrorOr;

namespace HrSystem.Application.Features.Attendance.Common;

/// <summary>
/// BUG-11: attendance belongs inside the employment, from the joining date to the last working day.
/// Every way of recording a day (quick check, manual entry, Excel import, branch device) asks the same question.
/// </summary>
public static class EmploymentPeriod
{
    public const string BeforeJoiningCode = "Attendance.BeforeJoiningDate";
    public const string AfterLastDayCode = "Attendance.AfterLastWorkingDay";

    /// <summary>The reason a day cannot hold attendance for this employee, or null when it can.</summary>
    public static Error? Refusal(DateTime? hiringDate, DateTime? terminationDate, DateTime date)
    {
        if (hiringDate.HasValue && date.Date < hiringDate.Value.Date)
            return Error.Validation(BeforeJoiningCode,
                $"Attendance date cannot be before employee joining date ({hiringDate.Value:yyyy-MM-dd}).");

        if (terminationDate.HasValue && date.Date > terminationDate.Value.Date)
            return Error.Validation(AfterLastDayCode,
                $"Attendance date cannot be after the employee's last working day ({terminationDate.Value:yyyy-MM-dd}).");

        return null;
    }
}
