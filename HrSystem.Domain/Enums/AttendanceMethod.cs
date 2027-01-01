namespace HrSystem.Domain.Enums;

public enum AttendanceMethod
{
    FaceId = 1,
    Location = 2,
    ExcelImport = 3,
    Fingerprint = 4,
    Manual = 5,

    /// <summary>P12: the auto check-out job closed the day at the branch's auto check-out time. Never sent by a client.</summary>
    Auto = 6
}
