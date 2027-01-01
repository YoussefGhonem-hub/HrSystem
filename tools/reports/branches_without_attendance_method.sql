-- D-11 (2027-01-01): READ-ONLY report. Changes nothing (SELECT only).
-- Branches where employees cannot take attendance today, so every working day could be counted as
-- absent (DeductAbsence is on by default). Existing branches are NOT changed automatically: HR or the
-- owner reviews this list and turns methods on per branch.
--
-- FaceId is refused by the API until P6-F (D-03), and Excel import / fingerprint need HR or a device,
-- so a branch whose only switched-on method is FaceId has no working self check-in.
--
-- Run: sqlcmd -S <server> -d <database> -i branches_without_attendance_method.sql -W -s ","
SET NOCOUNT ON;

WITH points AS (
    SELECT p.BranchId, COUNT(*) AS ActivePoints
    FROM Attendance.BranchCheckInPoints p
    WHERE p.IsDeleted = 0 AND p.IsActive = 1
    GROUP BY p.BranchId
)
SELECT
    o.NameEn                              AS Organization,
    b.NameEn                              AS Branch,
    b.Code                                AS BranchCode,
    CASE
        WHEN s.Id IS NULL THEN 'No attendance settings row'
        WHEN s.AllowLocation = 0 AND s.AllowManual = 0 AND s.AllowFingerprint = 0 AND s.AllowExcelImport = 0
            THEN CASE WHEN s.AllowFaceId = 1 THEN 'Only FaceId is on (disabled until P6-F)' ELSE 'Every method is off' END
        WHEN s.AllowLocation = 1 AND ISNULL(pt.ActivePoints, 0) = 0 AND s.AllowManual = 0
            AND s.AllowFingerprint = 0 AND s.AllowExcelImport = 0
            THEN 'Location is on but the branch has no active check-in point'
    END                                   AS Problem,
    s.AllowLocation, s.AllowManual, s.AllowFaceId, s.AllowFingerprint, s.AllowExcelImport,
    ISNULL(pt.ActivePoints, 0)            AS ActiveCheckInPoints,
    (SELECT COUNT(*) FROM Employee.Employees e
      WHERE e.BranchId = b.Id AND e.IsDeleted = 0)   AS Employees
FROM Organization.Branches b
JOIN Organization.Organizations o ON o.Id = b.TenantId
LEFT JOIN Attendance.BranchAttendanceSettings s ON s.BranchId = b.Id AND s.IsDeleted = 0
LEFT JOIN points pt ON pt.BranchId = b.Id
WHERE b.IsDeleted = 0 AND o.IsDeleted = 0
  AND (
        s.Id IS NULL
     OR (s.AllowLocation = 0 AND s.AllowManual = 0 AND s.AllowFingerprint = 0 AND s.AllowExcelImport = 0)
     OR (s.AllowLocation = 1 AND ISNULL(pt.ActivePoints, 0) = 0 AND s.AllowManual = 0
         AND s.AllowFingerprint = 0 AND s.AllowExcelImport = 0)
  )
ORDER BY o.NameEn, b.NameEn;
