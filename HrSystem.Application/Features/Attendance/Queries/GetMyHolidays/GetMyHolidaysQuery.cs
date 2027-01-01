using ErrorOr;
using HrSystem.Application.Common.Time;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Attendance.Queries.GetMyHolidays;

/// <summary>
/// MOB-GAP-18: the caller's branch holidays for a year (default: the branch's current year).
/// Recurring holidays are placed in that year, the same way attendance treats them.
/// </summary>
public record GetMyHolidaysQuery(int? Year) : IRequest<ErrorOr<GenericResponse<List<MyHolidayDto>>>>;

public record MyHolidayDto(string Date, string NameEn, string NameAr, string Type, bool IsRecurring);

public class GetMyHolidaysQueryHandler(ApplicationDbContext context, IClock clock)
    : IRequestHandler<GetMyHolidaysQuery, ErrorOr<GenericResponse<List<MyHolidayDto>>>>
{
    public async Task<ErrorOr<GenericResponse<List<MyHolidayDto>>>> Handle(GetMyHolidaysQuery request, CancellationToken cancellationToken)
    {
        var branchId = CurrentUser.BranchId;
        if (!branchId.HasValue)
            return GenericResponse<List<MyHolidayDto>>.SuccessResult(new List<MyHolidayDto>());

        var year = request.Year ?? (await BranchTime.TodayForCallerAsync(context, clock, cancellationToken)).Year;
        if (year < 2000 || year > 2100)
            return Error.Validation("Year.Invalid", "Year is out of range.");

        var rows = await context.BranchHolidays.AsNoTracking()
            .Where(h => h.BranchId == branchId && h.IsActive && !h.IsDeleted && (h.IsRecurring || h.Date.Year == year))
            .Select(h => new { h.Date, h.IsRecurring, h.RecurringMonth, h.RecurringDay, h.NameEn, h.NameAr, h.Type })
            .ToListAsync(cancellationToken);

        var list = new List<(DateTime Date, MyHolidayDto Dto)>();
        foreach (var h in rows)
        {
            DateTime date;
            if (h.IsRecurring)
            {
                var month = h.RecurringMonth ?? h.Date.Month;
                var day = Math.Min(h.RecurringDay ?? h.Date.Day, DateTime.DaysInMonth(year, month));
                date = new DateTime(year, month, day);
            }
            else
            {
                date = h.Date.Date;
            }
            list.Add((date, new MyHolidayDto(date.ToString("yyyy-MM-dd"), h.NameEn, h.NameAr, h.Type.ToString(), h.IsRecurring)));
        }

        var result = list.OrderBy(x => x.Date).ThenBy(x => x.Dto.NameEn).Select(x => x.Dto).ToList();
        return GenericResponse<List<MyHolidayDto>>.SuccessResult(result);
    }
}
