using System.Globalization;
using System.Text;
using ClosedXML.Excel;

namespace HrSystem.Application.Features.Attendance.Commands.ImportAttendanceExcel;

/// <summary>
/// Reads fingerprint-device exports. Columns are matched by header (English or Arabic, case and spaces ignored):
/// employee code, date, check-in, check-out. Times are branch wall-clock time.
/// </summary>
public static class AttendanceFileParser
{
    public sealed record Row(int RowNumber, string EmployeeCode, DateTime Date, TimeSpan? CheckInTime, TimeSpan? CheckOutTime);

    public sealed record ParseResult(List<Row> Rows, List<ImportAttendanceErrorDto> Errors);

    private static readonly string[] CodeHeaders =
        { "employeecode", "employee code", "code", "id", "emp code", "رقم الموظف", "كود الموظف", "employee_code", "emp_code", "employee id", "employeeid" };
    private static readonly string[] DateHeaders =
        { "date", "التاريخ", "attendance date", "attendance_date", "day" };
    private static readonly string[] CheckInHeaders =
        { "checkin", "check in", "checkintime", "check in time", "وقت الحضور", "الحضور", "check_in", "checkin_time", "in time", "in", "time in" };
    private static readonly string[] CheckOutHeaders =
        { "checkout", "check out", "checkouttime", "check out time", "وقت الانصراف", "الانصراف", "check_out", "checkout_time", "out time", "out", "time out" };

    private static readonly string[] InvariantDateFormats =
        { "yyyy-MM-dd", "yyyy/MM/dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "d-M-yyyy", "dd.MM.yyyy", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm" };
    private static readonly string[] TimeFormats =
        { @"h\:mm", @"hh\:mm", @"h\:mm\:ss", @"hh\:mm\:ss" };
    private static readonly string[] AmPmFormats =
        { "h:mm tt", "hh:mm tt", "h:mm:ss tt", "hh:mm:ss tt", "h:mmtt", "hh:mmtt" };

    // ── .xlsx ───────────────────────────────────────────────

    public static ParseResult ParseXlsx(Stream stream, string? dateFormat)
    {
        using var workbook = new XLWorkbook(stream);
        var sheet = workbook.Worksheets.FirstOrDefault();
        var rows = new List<Row>();
        var errors = new List<ImportAttendanceErrorDto>();
        if (sheet is null) return new ParseResult(rows, errors);

        var used = sheet.RangeUsed();
        if (used is null) return new ParseResult(rows, errors);

        var firstRow = used.FirstRow().RowNumber();
        var lastRow = used.LastRow().RowNumber();
        var lastCol = used.LastColumn().ColumnNumber();

        var headers = Enumerable.Range(1, lastCol)
            .Select(c => Normalize(sheet.Cell(firstRow, c).GetString()))
            .ToArray();
        if (!TryMapColumns(headers, errors, out var map)) return new ParseResult(rows, errors);

        for (var r = firstRow + 1; r <= lastRow; r++)
        {
            var codeCell = sheet.Cell(r, map.Code + 1);
            var dateCell = sheet.Cell(r, map.Date + 1);
            var inCell = map.CheckIn >= 0 ? sheet.Cell(r, map.CheckIn + 1) : null;
            var outCell = map.CheckOut >= 0 ? sheet.Cell(r, map.CheckOut + 1) : null;

            if (codeCell.IsEmpty() && dateCell.IsEmpty() && (inCell?.IsEmpty() ?? true) && (outCell?.IsEmpty() ?? true))
                continue;

            AddRow(rows, errors, r,
                CodeFromCell(codeCell),
                () => DateFromCell(dateCell, dateFormat), dateCell.GetFormattedString(),
                () => TimeFromCell(inCell), inCell?.GetFormattedString(),
                () => TimeFromCell(outCell), outCell?.GetFormattedString());
        }

        return new ParseResult(rows, errors);
    }

    private static string CodeFromCell(IXLCell cell)
    {
        if (cell.DataType == XLDataType.Number)
        {
            var number = cell.GetDouble();
            return number == Math.Floor(number)
                ? ((long)number).ToString(CultureInfo.InvariantCulture)
                : number.ToString(CultureInfo.InvariantCulture);
        }
        return cell.GetString().Trim();
    }

    private static DateTime? DateFromCell(IXLCell cell, string? dateFormat)
    {
        if (cell.IsEmpty()) return null;
        return cell.DataType switch
        {
            XLDataType.DateTime => cell.GetDateTime().Date,
            XLDataType.Number => FromOADate(cell.GetDouble())?.Date,
            _ => ParseDate(cell.GetString(), dateFormat)
        };
    }

    private static TimeSpan? TimeFromCell(IXLCell? cell)
    {
        if (cell is null || cell.IsEmpty()) return null;
        return cell.DataType switch
        {
            XLDataType.DateTime => cell.GetDateTime().TimeOfDay,
            XLDataType.TimeSpan => NormalizeTime(cell.GetTimeSpan()),
            XLDataType.Number => FromDayFraction(cell.GetDouble()),
            _ => ParseTime(cell.GetString())
        };
    }

    // ── .csv ────────────────────────────────────────────────

    public static ParseResult ParseCsv(Stream stream, string? dateFormat)
    {
        var rows = new List<Row>();
        var errors = new List<ImportAttendanceErrorDto>();

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var headerLine = reader.ReadLine();
        if (string.IsNullOrWhiteSpace(headerLine)) return new ParseResult(rows, errors);

        var separator = headerLine.Contains('\t') ? '\t' : headerLine.Contains(';') && !headerLine.Contains(',') ? ';' : ',';
        var headers = SplitCsvLine(headerLine, separator).Select(Normalize).ToArray();
        if (!TryMapColumns(headers, errors, out var map)) return new ParseResult(rows, errors);

        var rowNumber = 1;
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            rowNumber++;
            if (string.IsNullOrWhiteSpace(line)) continue;

            // A quoted field may hold a line break: keep reading until the quotes balance.
            while (line.Count(c => c == '"') % 2 == 1)
            {
                var next = reader.ReadLine();
                if (next is null) break;
                line += "\n" + next;
                rowNumber++;
            }

            var cells = SplitCsvLine(line, separator);
            string? Cell(int index) => index >= 0 && index < cells.Count ? cells[index].Trim() : null;

            var dateText = Cell(map.Date);
            var inText = Cell(map.CheckIn);
            var outText = Cell(map.CheckOut);

            AddRow(rows, errors, rowNumber,
                Cell(map.Code) ?? string.Empty,
                () => ParseDate(dateText, dateFormat), dateText,
                () => ParseTime(inText), inText,
                () => ParseTime(outText), outText);
        }

        return new ParseResult(rows, errors);
    }

    /// <summary>RFC 4180 split: quoted fields may hold the separator and doubled quotes.</summary>
    public static List<string> SplitCsvLine(string line, char separator)
    {
        var cells = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"') { current.Append('"'); i++; }
                    else inQuotes = false;
                }
                else current.Append(c);
            }
            else if (c == '"') inQuotes = true;
            else if (c == separator) { cells.Add(current.ToString()); current.Clear(); }
            else current.Append(c);
        }
        cells.Add(current.ToString());
        return cells;
    }

    // ── Shared ──────────────────────────────────────────────

    private sealed record ColumnMap(int Code, int Date, int CheckIn, int CheckOut);

    private static bool TryMapColumns(string[] headers, List<ImportAttendanceErrorDto> errors, out ColumnMap map)
    {
        map = new ColumnMap(Find(headers, CodeHeaders), Find(headers, DateHeaders), Find(headers, CheckInHeaders), Find(headers, CheckOutHeaders));
        if (map.Code < 0)
            errors.Add(new ImportAttendanceErrorDto { RowNumber = 1, ErrorMessage = "Cannot find 'EmployeeCode' column in the file header." });
        if (map.Date < 0)
            errors.Add(new ImportAttendanceErrorDto { RowNumber = 1, ErrorMessage = "Cannot find 'Date' column in the file header." });
        if (map.CheckIn < 0 && map.CheckOut < 0)
            errors.Add(new ImportAttendanceErrorDto { RowNumber = 1, ErrorMessage = "Cannot find a 'CheckIn' or 'CheckOut' column in the file header." });
        return map.Code >= 0 && map.Date >= 0 && (map.CheckIn >= 0 || map.CheckOut >= 0);
    }

    private static void AddRow(List<Row> rows, List<ImportAttendanceErrorDto> errors, int rowNumber, string code,
        Func<DateTime?> date, string? dateText, Func<TimeSpan?> checkIn, string? inText, Func<TimeSpan?> checkOut, string? outText)
    {
        code = code.Trim();
        if (string.IsNullOrWhiteSpace(code))
        {
            errors.Add(new ImportAttendanceErrorDto { RowNumber = rowNumber, ErrorMessage = "Employee code is empty." });
            return;
        }

        var parsedDate = Safe(date);
        if (!parsedDate.HasValue)
        {
            errors.Add(new ImportAttendanceErrorDto { RowNumber = rowNumber, EmployeeCode = code, ErrorMessage = $"Invalid date: '{dateText}'." });
            return;
        }

        var parsedIn = Safe(checkIn);
        if (!parsedIn.HasValue && !string.IsNullOrWhiteSpace(inText))
        {
            errors.Add(new ImportAttendanceErrorDto { RowNumber = rowNumber, EmployeeCode = code, ErrorMessage = $"Invalid check-in time: '{inText}'." });
            return;
        }

        var parsedOut = Safe(checkOut);
        if (!parsedOut.HasValue && !string.IsNullOrWhiteSpace(outText))
        {
            errors.Add(new ImportAttendanceErrorDto { RowNumber = rowNumber, EmployeeCode = code, ErrorMessage = $"Invalid check-out time: '{outText}'." });
            return;
        }

        if (!parsedIn.HasValue && !parsedOut.HasValue)
        {
            errors.Add(new ImportAttendanceErrorDto { RowNumber = rowNumber, EmployeeCode = code, ErrorMessage = "Both check-in and check-out times are empty." });
            return;
        }

        // DATA-13: the date is normalised here, once.
        rows.Add(new Row(rowNumber, code, parsedDate.Value.Date, parsedIn, parsedOut));
    }

    private static T? Safe<T>(Func<T?> read) where T : struct
    {
        try { return read(); }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or ArgumentException or OverflowException) { return null; }
    }

    public static DateTime? ParseDate(string? text, string? dateFormat)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();

        if (!string.IsNullOrWhiteSpace(dateFormat)
            && DateTime.TryParseExact(text, dateFormat.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var configured))
            return configured.Date;

        if (DateTime.TryParseExact(text, InvariantDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var known))
            return known.Date;

        // An Excel serial number written as text.
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial) && serial > 20000 && serial < 80000)
            return FromOADate(serial)?.Date;

        return null;
    }

    public static TimeSpan? ParseTime(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();

        if (TimeSpan.TryParseExact(text, TimeFormats, CultureInfo.InvariantCulture, out var span) && span < TimeSpan.FromDays(1))
            return span;
        if (DateTime.TryParseExact(text, AmPmFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var ampm))
            return ampm.TimeOfDay;
        // A full timestamp in the time column ("2026-12-01 08:05").
        if (DateTime.TryParseExact(text, InvariantDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var stamp))
            return stamp.TimeOfDay;
        // A fraction of a day written as text.
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var fraction) && fraction is >= 0 and < 1)
            return FromDayFraction(fraction);

        return null;
    }

    private static DateTime? FromOADate(double value)
    {
        if (value < 1 || value > 2958465) return null;
        return DateTime.FromOADate(value);
    }

    private static TimeSpan? FromDayFraction(double value)
    {
        var fraction = value - Math.Floor(value);
        if (value < 0) return null;
        // Round to the second: Excel stores 08:00 as 0.33333…
        return NormalizeTime(TimeSpan.FromSeconds(Math.Round(fraction * 86400)));
    }

    private static TimeSpan NormalizeTime(TimeSpan value)
    {
        var ticks = value.Ticks % TimeSpan.TicksPerDay;
        if (ticks < 0) ticks += TimeSpan.TicksPerDay;
        return TimeSpan.FromTicks(ticks);
    }

    private static string Normalize(string header) =>
        header.Trim().Trim('"').Trim('\uFEFF').ToLowerInvariant();

    private static int Find(string[] headers, string[] candidates)
    {
        for (var i = 0; i < headers.Length; i++)
            foreach (var candidate in candidates)
                if (headers[i] == candidate || headers[i].Replace(" ", "").Replace("_", "") == candidate.Replace(" ", "").Replace("_", ""))
                    return i;
        return -1;
    }
}
