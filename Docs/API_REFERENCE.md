# HR System API reference

> Generated from the OpenAPI document by `tools/api-docs/generate_api_docs.py`. Do not edit by hand.

322 operations in 33 groups. Base URL: `https://<host>/` (every route below starts with `/api/`).

## Conventions

- **Auth:** `Authorization: Bearer <accessToken>` from `POST /api/Auth/login`; renew with `POST /api/Auth/refresh`. Who may call what is the permission matrix in `PHASES_ROADMAP.md` section 10.
- **Language:** `Accept-Language: ar` or `en` picks the language of messages and bilingual fields.
- **SuperAdmin:** sends `X-Organization-Id` to act inside one organization.
- **Envelope:** `{ "success": bool, "message": string, "data": ..., "errors": [string] }`. Lists are paged: `pageNumber`, `pageSize` (at most 100), and the answer has `items`, `totalCount`, `totalPages`.
- **Errors:** 400 invalid input, 401 not signed in, 403 not allowed or outside your branch or organization, 404 not found, 409 changed by someone else, 429 too many requests.
- **Tracing:** every response carries `X-Correlation-ID`; quote it when reporting a problem.
- **Health:** `GET /health` (anonymous) reports the database and file storage.

## Groups

- [App](#app) (1)
- [Attendance](#attendance) (21)
- [AttendanceDevices](#attendancedevices) (4)
- [AttendanceMaintenance](#attendancemaintenance) (1)
- [AttendanceReports](#attendancereports) (7)
- [AuditLogs](#auditlogs) (2)
- [Auth](#auth) (3)
- [Branches](#branches) (5)
- [BranchRequestSettings](#branchrequestsettings) (8)
- [Departments](#departments) (6)
- [Devices](#devices) (2)
- [EmployeeAssets](#employeeassets) (6)
- [EmployeeRequestDecisions](#employeerequestdecisions) (5)
- [EmployeeRequestLimits](#employeerequestlimits) (2)
- [EmployeeRequests](#employeerequests) (9)
- [EmployeeRequestSubmissions](#employeerequestsubmissions) (8)
- [Employees](#employees) (33)
- [EndOfService](#endofservice) (6)
- [FinalSettlements](#finalsettlements) (10)
- [Goals](#goals) (10)
- [JobTitles](#jobtitles) (5)
- [KPIs](#kpis) (5)
- [LeaveBalances](#leavebalances) (5)
- [Loans](#loans) (7)
- [Lookups](#lookups) (27)
- [Notifications](#notifications) (4)
- [Organizations](#organizations) (21)
- [Payroll](#payroll) (26)
- [PerformanceReviews](#performancereviews) (9)
- [RequestSettings](#requestsettings) (2)
- [RequestTypes](#requesttypes) (45)
- [TaxTables](#taxtables) (3)
- [Users](#users) (14)

## App

### `GET /api/App/version`

| Parameter | In | Type | Required |
|---|---|---|---|
| `platform` | query | string | no |

## Attendance

### `GET /api/Attendance`

| Parameter | In | Type | Required |
|---|---|---|---|
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |
| `employeeId` | query | string(uuid) | no |
| `startDate` | query | string(date-time) | no |
| `endDate` | query | string(date-time) | no |
| `statusId` | query | string(uuid) | no |
| `isLate` | query | boolean | no |
| `isOvertime` | query | boolean | no |
| `searchTerm` | query | string | no |
| `sortBy` | query | string | no |
| `sortDescending` | query | boolean | no |

### `POST /api/Attendance`

Body (application/json): `CreateAttendanceCommand`

| Field | Type | Required |
|---|---|---|
| `employeeId` | string(uuid) | no |
| `date` | string(date-time) | no |
| `checkInTime` | string(date-span)? | no |
| `checkOutTime` | string(date-span)? | no |
| `statusId` | string(uuid) | no |
| `deviceId` | string? | no |
| `checkInDeviceId` | string? | no |
| `checkOutDeviceId` | string? | no |
| `notes` | string? | no |

### `POST /api/Attendance/biometrics/enroll`

### `POST /api/Attendance/biometrics/verify`

### `GET /api/Attendance/branches/{branchId}/check-in-points`

| Parameter | In | Type | Required |
|---|---|---|---|
| `branchId` | path | string(uuid) | yes |

### `POST /api/Attendance/branches/{branchId}/check-in-points`

| Parameter | In | Type | Required |
|---|---|---|---|
| `branchId` | path | string(uuid) | yes |

Body (application/json): `CreateCheckInPointCommand`

| Field | Type | Required |
|---|---|---|
| `branchId` | string(uuid) | no |
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `description` | string? | no |
| `latitude` | number(double) | no |
| `longitude` | number(double) | no |
| `radiusMeters` | integer(int32)? | no |
| `isCheckInPoint` | boolean | no |
| `isCheckOutPoint` | boolean | no |
| `isActive` | boolean | no |
| `address` | string? | no |
| `displayOrder` | integer(int32) | no |

### `POST /api/Attendance/branches/{branchId}/import`

| Parameter | In | Type | Required |
|---|---|---|---|
| `branchId` | path | string(uuid) | yes |
| `skipDuplicates` | query | boolean | no |

Body (multipart/form-data): `object`

| Field | Type | Required |
|---|---|---|
| `file` | string(binary) | no |

### `GET /api/Attendance/branches/{branchId}/settings`

| Parameter | In | Type | Required |
|---|---|---|---|
| `branchId` | path | string(uuid) | yes |

### `PUT /api/Attendance/branches/{branchId}/settings`

| Parameter | In | Type | Required |
|---|---|---|---|
| `branchId` | path | string(uuid) | yes |

Body (application/json): `UpsertBranchAttendanceSettingCommand`

| Field | Type | Required |
|---|---|---|
| `branchId` | string(uuid) | no |
| `primaryMethod` | AttendanceMethod | no |
| `allowFaceId` | boolean | no |
| `allowLocation` | boolean | no |
| `allowExcelImport` | boolean | no |
| `allowFingerprint` | boolean | no |
| `allowManual` | boolean | no |
| `requireLocationValidation` | boolean | no |
| `defaultGeofenceRadiusMeters` | integer(int32) | no |
| `autoCheckoutEnabled` | boolean | no |
| `autoCheckoutTime` | string(date-span)? | no |
| `faceIdConfidenceThreshold` | number(double) | no |
| `faceIdRequireLiveness` | boolean | no |
| `excelImportSkipDuplicates` | boolean | no |
| `excelDateFormat` | string? | no |
| `allowMultipleCheckInsPerDay` | boolean | no |
| `minCheckInDurationMinutes` | integer(int32) | no |
| `notes` | string? | no |
| `missingCheckoutPolicy` | MissingCheckoutPolicy | no |

### `POST /api/Attendance/check`

| Parameter | In | Type | Required |
|---|---|---|---|
| `Idempotency-Key` | header | string | no |

Body (application/json): `CheckInOutCommand`

| Field | Type | Required |
|---|---|---|
| `employeeId` | string(uuid)? | no |
| `punchType` | AttendancePunchType | no |
| `method` | AttendanceMethod | no |
| `latitude` | number(double)? | no |
| `longitude` | number(double)? | no |
| `faceTemplateBase64` | string? | no |
| `deviceId` | string? | no |
| `eventTime` | string(date-time)? | no |
| `notes` | string? | no |

### `PUT /api/Attendance/check-in-points/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateCheckInPointCommand`

| Field | Type | Required |
|---|---|---|
| `id` | string(uuid) | no |
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `description` | string? | no |
| `latitude` | number(double) | no |
| `longitude` | number(double) | no |
| `radiusMeters` | integer(int32)? | no |
| `isCheckInPoint` | boolean | no |
| `isCheckOutPoint` | boolean | no |
| `isActive` | boolean | no |
| `address` | string? | no |
| `displayOrder` | integer(int32) | no |

### `DELETE /api/Attendance/check-in-points/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `GET /api/Attendance/dashboard`

| Parameter | In | Type | Required |
|---|---|---|---|
| `date` | query | string(date-time) | no |

### `GET /api/Attendance/history`

| Parameter | In | Type | Required |
|---|---|---|---|
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |
| `employeeId` | query | string(uuid) | no |
| `startDate` | query | string(date-time) | no |
| `endDate` | query | string(date-time) | no |
| `statusId` | query | string(uuid) | no |
| `isLate` | query | boolean | no |
| `isOvertime` | query | boolean | no |
| `searchTerm` | query | string | no |
| `sortBy` | query | string | no |
| `sortDescending` | query | boolean | no |

### `GET /api/Attendance/me/holidays`

| Parameter | In | Type | Required |
|---|---|---|---|
| `year` | query | integer(int32) | no |

### `GET /api/Attendance/me/schedule`

### `POST /api/Attendance/quick-check`

Body (application/json): `QuickCheckInOutCommand`

| Field | Type | Required |
|---|---|---|
| `employeeId` | string(uuid) | no |
| `punchType` | AttendancePunchType | no |
| `eventDateTime` | string(date-time) | no |

### `GET /api/Attendance/team/today`

### `GET /api/Attendance/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/Attendance/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateAttendanceCommand`

| Field | Type | Required |
|---|---|---|
| `id` | string(uuid) | no |
| `checkInTime` | string(date-span)? | no |
| `checkOutTime` | string(date-span)? | no |
| `statusId` | string(uuid) | no |
| `deviceId` | string? | no |
| `checkInDeviceId` | string? | no |
| `checkOutDeviceId` | string? | no |
| `notes` | string? | no |
| `approvedBy` | string? | no |

### `DELETE /api/Attendance/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

## AttendanceDevices

### `GET /api/Attendance/devices`

| Parameter | In | Type | Required |
|---|---|---|---|
| `branchId` | query | string(uuid) | no |

### `POST /api/Attendance/devices`

Body (application/json): `RegisterDeviceForm`

| Field | Type | Required |
|---|---|---|
| `branchId` | string(uuid) | no |
| `name` | string? | no |

### `POST /api/Attendance/devices/punch`

| Parameter | In | Type | Required |
|---|---|---|---|
| `X-Device-Key` | header | string | no |

Body (application/json): `DevicePunchForm`

| Field | Type | Required |
|---|---|---|
| `employeeCode` | string? | no |
| `punchType` | AttendancePunchType | no |
| `eventTime` | string(date-time)? | no |

### `DELETE /api/Attendance/devices/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

## AttendanceMaintenance

### `POST /api/Attendance/maintenance/utc-self-punch-fix`

| Parameter | In | Type | Required |
|---|---|---|---|
| `apply` | query | boolean | no |

## AttendanceReports

### `GET /api/attendance-reports/absenteeism`

| Parameter | In | Type | Required |
|---|---|---|---|
| `fromDate` | query | string(date-time) | no |
| `toDate` | query | string(date-time) | no |
| `departmentId` | query | string(uuid) | no |
| `employeeId` | query | string(uuid) | no |
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |
| `format` | query | string | no |

### `GET /api/attendance-reports/daily`

| Parameter | In | Type | Required |
|---|---|---|---|
| `date` | query | string(date-time) | no |
| `departmentId` | query | string(uuid) | no |
| `employeeId` | query | string(uuid) | no |
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |
| `format` | query | string | no |

### `GET /api/attendance-reports/departments`

| Parameter | In | Type | Required |
|---|---|---|---|
| `fromDate` | query | string(date-time) | no |
| `toDate` | query | string(date-time) | no |
| `departmentId` | query | string(uuid) | no |
| `format` | query | string | no |

### `GET /api/attendance-reports/late-arrivals`

| Parameter | In | Type | Required |
|---|---|---|---|
| `fromDate` | query | string(date-time) | no |
| `toDate` | query | string(date-time) | no |
| `departmentId` | query | string(uuid) | no |
| `employeeId` | query | string(uuid) | no |
| `format` | query | string | no |

### `GET /api/attendance-reports/monthly-summary`

| Parameter | In | Type | Required |
|---|---|---|---|
| `month` | query | integer(int32) | no |
| `year` | query | integer(int32) | no |
| `departmentId` | query | string(uuid) | no |
| `employeeId` | query | string(uuid) | no |
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |
| `format` | query | string | no |

### `GET /api/attendance-reports/overtime`

| Parameter | In | Type | Required |
|---|---|---|---|
| `fromDate` | query | string(date-time) | no |
| `toDate` | query | string(date-time) | no |
| `departmentId` | query | string(uuid) | no |
| `employeeId` | query | string(uuid) | no |
| `format` | query | string | no |

### `GET /api/attendance-reports/payroll`

| Parameter | In | Type | Required |
|---|---|---|---|
| `month` | query | integer(int32) | no |
| `year` | query | integer(int32) | no |
| `departmentId` | query | string(uuid) | no |
| `employeeId` | query | string(uuid) | no |
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |
| `format` | query | string | no |

## AuditLogs

### `GET /api/AuditLogs`

| Parameter | In | Type | Required |
|---|---|---|---|
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |
| `module` | query | string | no |
| `entityName` | query | string | no |
| `entityId` | query | string(uuid) | no |
| `action` | query | string | no |
| `userId` | query | string(uuid) | no |
| `fromDate` | query | string(date-time) | no |
| `toDate` | query | string(date-time) | no |
| `searchTerm` | query | string | no |

### `GET /api/AuditLogs/entity/{entityId}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `entityId` | path | string(uuid) | yes |
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |

## Auth

### `POST /api/Auth/login`

Body (application/json): `LoginCommand`

| Field | Type | Required |
|---|---|---|
| `username` | string? | no |
| `password` | string? | no |

### `POST /api/Auth/logout`

Body (application/json): `LogoutCommand`

| Field | Type | Required |
|---|---|---|
| `refreshToken` | string? | no |

### `POST /api/Auth/refresh`

Body (application/json): `RefreshSessionCommand`

| Field | Type | Required |
|---|---|---|
| `refreshToken` | string? | no |

## Branches

### `GET /api/Branches`

| Parameter | In | Type | Required |
|---|---|---|---|
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |
| `searchTerm` | query | string | no |
| `countryId` | query | string(uuid) | no |
| `isActive` | query | boolean | no |
| `sortBy` | query | string | no |
| `sortDescending` | query | boolean | no |

### `POST /api/Branches`

Body (application/json): `CreateBranchCommand`

| Field | Type | Required |
|---|---|---|
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `code` | string? | no |
| `description` | string? | no |
| `countryId` | string(uuid) | no |
| `city` | string? | no |
| `addressAr` | string? | no |
| `addressEn` | string? | no |
| `postalCode` | string? | no |
| `latitude` | number(double)? | no |
| `longitude` | number(double)? | no |
| `phoneNumber` | string? | no |
| `email` | string? | no |
| `fax` | string? | no |
| `timeZone` | string? | no |
| `currency` | string? | no |
| `language` | string? | no |
| `isHeadquarter` | boolean | no |
| `openingDate` | string(date-time)? | no |
| `branchManagerId` | string(uuid)? | no |

### `GET /api/Branches/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/Branches/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateBranchCommand`

| Field | Type | Required |
|---|---|---|
| `id` | string(uuid) | no |
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `description` | string? | no |
| `city` | string? | no |
| `addressAr` | string? | no |
| `addressEn` | string? | no |
| `postalCode` | string? | no |
| `latitude` | number(double)? | no |
| `longitude` | number(double)? | no |
| `phoneNumber` | string? | no |
| `email` | string? | no |
| `fax` | string? | no |
| `timeZone` | string? | no |
| `currency` | string? | no |
| `language` | string? | no |
| `isActive` | boolean | no |
| `branchManagerId` | string(uuid)? | no |

### `DELETE /api/Branches/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

## BranchRequestSettings

### `GET /api/BranchRequestSettings`

| Parameter | In | Type | Required |
|---|---|---|---|
| `branchId` | query | string(uuid) | no |
| `requestTypeId` | query | string(uuid) | no |

### `POST /api/BranchRequestSettings`

Body (application/json): `CreateBranchRequestSettingDto[]`

### `GET /api/BranchRequestSettings/branches-summary`

### `GET /api/BranchRequestSettings/branches/{branchId}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `branchId` | path | string(uuid) | yes |

### `POST /api/BranchRequestSettings/branches/{branchId}/initialize`

| Parameter | In | Type | Required |
|---|---|---|---|
| `branchId` | path | string(uuid) | yes |

Body (application/json): `InitializeBranchSettingsDto`

| Field | Type | Required |
|---|---|---|
| `branchId` | string(uuid) | no |
| `enableAllRequestTypes` | boolean | no |

### `GET /api/BranchRequestSettings/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/BranchRequestSettings/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateBranchRequestSettingDto`

| Field | Type | Required |
|---|---|---|
| `id` | string(uuid) | no |
| `isVisibleToEmployees` | boolean | no |
| `allowEmployeesToSubmit` | boolean | no |
| `maxOpenRequests` | integer(int32)? | no |
| `customInstructions` | string? | no |

### `DELETE /api/BranchRequestSettings/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

## Departments

### `GET /api/Departments`

| Parameter | In | Type | Required |
|---|---|---|---|
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |
| `searchTerm` | query | string | no |
| `branchId` | query | string(uuid) | no |
| `sortBy` | query | string | no |
| `sortDescending` | query | boolean | no |

### `POST /api/Departments`

Body (application/json): `CreateDepartmentCommand`

| Field | Type | Required |
|---|---|---|
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `description` | string? | no |
| `managerId` | string(uuid)? | no |
| `parentDepartmentId` | string(uuid)? | no |
| `branchId` | string(uuid)? | no |
| `isHrDepartment` | boolean | no |
| `code` | string? | no |
| `sortOrder` | integer(int32)? | no |

### `GET /api/Departments/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/Departments/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateDepartmentCommand`

| Field | Type | Required |
|---|---|---|
| `id` | string(uuid) | no |
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `description` | string? | no |
| `managerId` | string(uuid)? | no |
| `parentDepartmentId` | string(uuid)? | no |
| `branchId` | string(uuid)? | no |
| `isHrDepartment` | boolean? | no |

### `DELETE /api/Departments/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `POST /api/Departments/{id}/manager`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `AssignDepartmentManagerCommand`

| Field | Type | Required |
|---|---|---|
| `departmentId` | string(uuid) | no |
| `employeeId` | string(uuid) | no |

## Devices

### `POST /api/devices/fcm-token`

Body (application/json): `RegisterDeviceCommand`

| Field | Type | Required |
|---|---|---|
| `token` | string? | no |
| `platform` | string? | no |
| `language` | string? | no |

### `DELETE /api/devices/fcm-token`

Body (application/json): `RemoveDeviceCommand`

| Field | Type | Required |
|---|---|---|
| `token` | string? | no |

## EmployeeAssets

### `GET /api/EmployeeAssets`

| Parameter | In | Type | Required |
|---|---|---|---|
| `employeeId` | query | string(uuid) | no |
| `assetType` | query | string | no |
| `status` | query | string | no |
| `assignedDateFrom` | query | string(date-time) | no |
| `assignedDateTo` | query | string(date-time) | no |
| `sortBy` | query | string | no |
| `isDescending` | query | boolean | no |
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |

### `POST /api/EmployeeAssets`

Body (multipart/form-data): `object`

| Field | Type | Required |
|---|---|---|
| `EmployeeId` | string(uuid) | no |
| `AssetType` | string | no |
| `AssetName` | string | no |
| `SerialNumber` | string | no |
| `Model` | string | no |
| `Description` | string | no |
| `AssignedDate` | string(date-time) | no |
| `Value` | number(double) | no |
| `Condition` | string | no |
| `Image` | string(binary) | no |

### `GET /api/EmployeeAssets/me`

| Parameter | In | Type | Required |
|---|---|---|---|
| `assetType` | query | string | no |
| `status` | query | string | no |
| `assignedDateFrom` | query | string(date-time) | no |
| `assignedDateTo` | query | string(date-time) | no |
| `sortBy` | query | string | no |
| `isDescending` | query | boolean | no |
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |

### `GET /api/EmployeeAssets/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/EmployeeAssets/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (multipart/form-data): `object`

| Field | Type | Required |
|---|---|---|
| `Id` | string(uuid) | no |
| `AssetType` | string | no |
| `AssetName` | string | no |
| `SerialNumber` | string | no |
| `Model` | string | no |
| `Description` | string | no |
| `AssignedDate` | string(date-time) | no |
| `ReturnDate` | string(date-time) | no |
| `IsReturned` | boolean | no |
| `Value` | number(double) | no |
| `Condition` | string | no |
| `ReturnNotes` | string | no |
| `Image` | string(binary) | no |

### `DELETE /api/EmployeeAssets/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

## EmployeeRequestDecisions

### `POST /api/EmployeeRequests/{requestId}/approval`

| Parameter | In | Type | Required |
|---|---|---|---|
| `requestId` | path | string(uuid) | yes |

Body (application/json): `ApprovalDto`

| Field | Type | Required |
|---|---|---|
| `isApproved` | boolean | no |
| `comments` | string? | no |
| `loanAmount` | number(double)? | no |
| `loanInstallmentMonths` | integer(int32)? | no |
| `loanMonthlyDeduction` | number(double)? | no |
| `loanStartDate` | string(date-time)? | no |
| `trainingApprovedBudget` | number(double)? | no |
| `feedbackResponse` | string? | no |

### `POST /api/EmployeeRequests/{requestId}/cancel`

| Parameter | In | Type | Required |
|---|---|---|---|
| `requestId` | path | string(uuid) | yes |

Body (application/json): `CancelRequestDto`

| Field | Type | Required |
|---|---|---|
| `reason` | string? | no |

### `POST /api/EmployeeRequests/{requestId}/hr-approval`

| Parameter | In | Type | Required |
|---|---|---|---|
| `requestId` | path | string(uuid) | yes |

Body (application/json): `ApprovalDto`

| Field | Type | Required |
|---|---|---|
| `isApproved` | boolean | no |
| `comments` | string? | no |
| `loanAmount` | number(double)? | no |
| `loanInstallmentMonths` | integer(int32)? | no |
| `loanMonthlyDeduction` | number(double)? | no |
| `loanStartDate` | string(date-time)? | no |
| `trainingApprovedBudget` | number(double)? | no |
| `feedbackResponse` | string? | no |

### `POST /api/EmployeeRequests/{requestId}/manager-approval`

| Parameter | In | Type | Required |
|---|---|---|---|
| `requestId` | path | string(uuid) | yes |

Body (application/json): `ApprovalDto`

| Field | Type | Required |
|---|---|---|
| `isApproved` | boolean | no |
| `comments` | string? | no |
| `loanAmount` | number(double)? | no |
| `loanInstallmentMonths` | integer(int32)? | no |
| `loanMonthlyDeduction` | number(double)? | no |
| `loanStartDate` | string(date-time)? | no |
| `trainingApprovedBudget` | number(double)? | no |
| `feedbackResponse` | string? | no |

### `POST /api/EmployeeRequests/{requestId}/training-completion`

| Parameter | In | Type | Required |
|---|---|---|---|
| `requestId` | path | string(uuid) | yes |

Body (application/json): `CompleteTrainingDto`

| Field | Type | Required |
|---|---|---|
| `certificationObtained` | boolean | no |
| `certificateUrl` | string? | no |

## EmployeeRequestLimits

### `GET /api/employee-request-limits/{employeeId}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `employeeId` | path | string(uuid) | yes |

### `POST /api/employee-request-limits/{employeeId}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `employeeId` | path | string(uuid) | yes |

Body (application/json): `UpsertEmployeeRequestLimitsRequest`

| Field | Type | Required |
|---|---|---|
| `vacationLimits` | VacationLimitPayload[] | no |
| `permissionLimits` | PermissionLimitPayload[] | no |
| `globalPermissionLimit` | GlobalPermissionLimitPayload | no |

## EmployeeRequests

### `GET /api/EmployeeRequests/available`

| Parameter | In | Type | Required |
|---|---|---|---|
| `branchId` | query | string(uuid) | no |

### `GET /api/EmployeeRequests/dashboard`

| Parameter | In | Type | Required |
|---|---|---|---|
| `requestTypeCode` | query | string | no |
| `status` | query | EmployeeRequestStatus | no |
| `startDateFrom` | query | string(date-time) | no |
| `startDateTo` | query | string(date-time) | no |
| `sortBy` | query | string | no |
| `sortDescending` | query | boolean | no |
| `myRequestsPageNumber` | query | integer(int32) | no |
| `myRequestsPageSize` | query | integer(int32) | no |
| `pendingApprovalPageNumber` | query | integer(int32) | no |
| `pendingApprovalPageSize` | query | integer(int32) | no |

### `GET /api/EmployeeRequests/employee/{employeeId}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `employeeId` | path | string(uuid) | yes |
| `requestTypeCode` | query | string | no |
| `requestTypeCodes` | query | string[] | no |
| `status` | query | EmployeeRequestStatus | no |
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |

### `GET /api/EmployeeRequests/me`

| Parameter | In | Type | Required |
|---|---|---|---|
| `requestTypeCode` | query | string | no |

### `GET /api/EmployeeRequests/overview`

| Parameter | In | Type | Required |
|---|---|---|---|
| `searchTerm` | query | string | no |
| `requestTypeCode` | query | string | no |
| `status` | query | EmployeeRequestStatus | no |
| `requestedFrom` | query | string(date-time) | no |
| `requestedTo` | query | string(date-time) | no |
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |
| `sortBy` | query | string | no |
| `sortDescending` | query | boolean | no |

### `GET /api/EmployeeRequests/permission/balances`

| Parameter | In | Type | Required |
|---|---|---|---|
| `year` | query | integer(int32) | no |
| `month` | query | integer(int32) | no |

### `GET /api/EmployeeRequests/permission/monthly-hours`

| Parameter | In | Type | Required |
|---|---|---|---|
| `permissionTypeId` | query | string(uuid) | no |
| `year` | query | integer(int32) | no |
| `month` | query | integer(int32) | no |

### `GET /api/EmployeeRequests/vacation`

| Parameter | In | Type | Required |
|---|---|---|---|
| `status` | query | EmployeeRequestStatus | no |
| `vacationTypeId` | query | string(uuid) | no |
| `startDateFrom` | query | string(date-time) | no |
| `startDateTo` | query | string(date-time) | no |
| `employeeId` | query | string(uuid) | no |
| `sortBy` | query | string | no |
| `sortDescending` | query | boolean | no |
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |

### `GET /api/EmployeeRequests/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

## EmployeeRequestSubmissions

### `POST /api/EmployeeRequests/attendance-correction`

Body (multipart/form-data): `object`

| Field | Type | Required |
|---|---|---|
| `Title` | string | no |
| `Description` | string | no |
| `AttendanceCorrectionTypeId` | string(uuid) | no |
| `AttendanceDate` | string(date-time) | no |
| `CorrectedTime` | string(date-span) | no |
| `Reason` | string | no |
| `Attachment` | string(binary) | no |
| `EmployeeId` | string(uuid) | no |
| `BranchId` | string(uuid) | no |

### `POST /api/EmployeeRequests/feedback`

Body (multipart/form-data): `object`

| Field | Type | Required |
|---|---|---|
| `Title` | string | no |
| `Description` | string | no |
| `FeedbackTypeId` | string(uuid) | no |
| `FeedbackContent` | string | no |
| `IsAnonymous` | boolean | no |
| `Rating` | integer(int32) | no |
| `TargetDepartment` | string | no |
| `TargetPerson` | string | no |
| `SuggestedImprovement` | string | no |
| `ResponseRequired` | boolean | no |
| `Attachment` | string(binary) | no |
| `EmployeeId` | string(uuid) | no |
| `BranchId` | string(uuid) | no |

### `POST /api/EmployeeRequests/miscellaneous`

Body (multipart/form-data): `object`

| Field | Type | Required |
|---|---|---|
| `Title` | string | no |
| `Description` | string | no |
| `StartDate` | string(date-time) | no |
| `EndDate` | string(date-time) | no |
| `MiscellaneousTypeId` | string(uuid) | no |
| `AdditionalNotes` | string | no |
| `ReferenceNumber` | string | no |
| `Priority` | string | no |
| `ExpectedCompletionDate` | string(date-time) | no |
| `Attachment` | string(binary) | no |
| `EmployeeId` | string(uuid) | no |
| `BranchId` | string(uuid) | no |

### `POST /api/EmployeeRequests/overtime`

Body (multipart/form-data): `object`

| Field | Type | Required |
|---|---|---|
| `Title` | string | no |
| `Description` | string | no |
| `OvertimeTypeId` | string(uuid) | no |
| `OvertimeDate` | string(date-time) | no |
| `PlannedHours` | string(date-span) | no |
| `ProjectCode` | string | no |
| `TaskDescription` | string | no |
| `Attachment` | string(binary) | no |
| `EmployeeId` | string(uuid) | no |
| `BranchId` | string(uuid) | no |

### `POST /api/EmployeeRequests/permission`

Body (multipart/form-data): `object`

| Field | Type | Required |
|---|---|---|
| `Title` | string | no |
| `Description` | string | no |
| `PermissionDate` | string(date-time) | no |
| `FromTime` | string(date-span) | no |
| `ToTime` | string(date-span) | no |
| `TotalHours` | number(double) | no |
| `PermissionTypeId` | string(uuid) | no |
| `Reason` | string | no |
| `Attachment` | string(binary) | no |
| `EmployeeId` | string(uuid) | no |
| `BranchId` | string(uuid) | no |

### `POST /api/EmployeeRequests/personal`

Body (multipart/form-data): `object`

| Field | Type | Required |
|---|---|---|
| `Title` | string | no |
| `Description` | string | no |
| `StartDate` | string(date-time) | no |
| `EndDate` | string(date-time) | no |
| `PersonalTypeId` | string(uuid) | no |
| `Reason` | string | no |
| `IsUrgent` | boolean | no |
| `RequiresConfidentiality` | boolean | no |
| `PreferredContactMethod` | string | no |
| `AdditionalContactInfo` | string | no |
| `Attachment` | string(binary) | no |
| `EmployeeId` | string(uuid) | no |
| `BranchId` | string(uuid) | no |

### `POST /api/EmployeeRequests/training`

Body (multipart/form-data): `object`

| Field | Type | Required |
|---|---|---|
| `Title` | string | no |
| `Description` | string | no |
| `TrainingTypeId` | string(uuid) | no |
| `TrainingName` | string | no |
| `TrainingProvider` | string | no |
| `TrainingLocation` | string | no |
| `TrainingStartDate` | string(date-time) | no |
| `TrainingEndDate` | string(date-time) | no |
| `DurationDays` | integer(int32) | no |
| `EstimatedCost` | number(double) | no |
| `Currency` | string | no |
| `Objectives` | string | no |
| `ExpectedOutcome` | string | no |
| `Attachment` | string(binary) | no |
| `EmployeeId` | string(uuid) | no |
| `BranchId` | string(uuid) | no |

### `POST /api/EmployeeRequests/vacation`

Body (multipart/form-data): `object`

| Field | Type | Required |
|---|---|---|
| `Title` | string | no |
| `Description` | string | no |
| `StartDate` | string(date-time) | no |
| `EndDate` | string(date-time) | no |
| `VacationTypeId` | string(uuid) | no |
| `TotalDays` | number(double) | no |
| `IsHalfDay` | boolean | no |
| `Attachment` | string(binary) | no |
| `EmergencyContactName` | string | no |
| `EmergencyContactPhone` | string | no |
| `EmployeeId` | string(uuid) | no |
| `BranchId` | string(uuid) | no |

## Employees

### `GET /api/Employees`

| Parameter | In | Type | Required |
|---|---|---|---|
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |
| `searchTerm` | query | string | no |
| `statusId` | query | string(uuid) | no |
| `departmentId` | query | string(uuid) | no |
| `branchId` | query | string(uuid) | no |
| `jobTitleId` | query | string(uuid) | no |
| `managerId` | query | string(uuid) | no |
| `sortBy` | query | string | no |
| `sortDescending` | query | boolean | no |

### `POST /api/Employees/direct-manager`

Body (application/json): `AssignDirectManagerCommand`

| Field | Type | Required |
|---|---|---|
| `employeeId` | string(uuid) | no |
| `directManagerId` | string(uuid) | no |

### `GET /api/Employees/directory`

| Parameter | In | Type | Required |
|---|---|---|---|
| `search` | query | string | no |
| `departmentId` | query | string(uuid) | no |
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |

### `GET /api/Employees/documents/pending`

### `PUT /api/Employees/documents/{documentId}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `documentId` | path | string(uuid) | yes |

Body (multipart/form-data): `object`

| Field | Type | Required |
|---|---|---|
| `DocumentId` | string(uuid) | no |
| `DocumentType` | EmployeeDocumentType | no |
| `DocumentName` | string | no |
| `Description` | string | no |
| `ExpiryDate` | string(date-time) | no |
| `File` | string(binary) | no |

### `GET /api/Employees/documents/{documentId}/download`

| Parameter | In | Type | Required |
|---|---|---|---|
| `documentId` | path | string(uuid) | yes |

### `GET /api/Employees/documents/{documentId}/download-url`

| Parameter | In | Type | Required |
|---|---|---|---|
| `documentId` | path | string(uuid) | yes |

### `POST /api/Employees/documents/{documentId}/review`

| Parameter | In | Type | Required |
|---|---|---|---|
| `documentId` | path | string(uuid) | yes |

Body (application/json): `ReviewDocumentRequest`

| Field | Type | Required |
|---|---|---|
| `approve` | boolean | no |
| `note` | string? | no |

### `POST /api/Employees/full`

Body (multipart/form-data): `object`

| Field | Type | Required |
|---|---|---|
| `PersonalInfo.FirstNameAr` | string | no |
| `PersonalInfo.LastNameAr` | string | no |
| `PersonalInfo.FirstNameEn` | string | no |
| `PersonalInfo.LastNameEn` | string | no |
| `PersonalInfo.NationalId` | string | no |
| `PersonalInfo.PassportNumber` | string | no |
| `PersonalInfo.DateOfBirth` | string(date-time) | no |
| `PersonalInfo.GenderId` | string(uuid) | no |
| `PersonalInfo.MaritalStatusId` | string(uuid) | no |
| `PersonalInfo.Email` | string | no |
| `PersonalInfo.PhoneNumber` | string | no |
| `PersonalInfo.MobileNumber` | string | no |
| `PersonalInfo.AddressAr` | string | no |
| `PersonalInfo.AddressEn` | string | no |
| `PersonalInfo.City` | string | no |
| `PersonalInfo.Country` | string | no |
| `JobInfo.DepartmentId` | string(uuid) | no |
| `JobInfo.JobTitleId` | string(uuid) | no |
| `JobInfo.DirectManagerId` | string(uuid) | no |
| `JobInfo.BranchId` | string(uuid) | no |
| `JobInfo.ContractTypeId` | string(uuid) | no |
| `JobInfo.HiringDate` | string(date-time) | no |
| `JobInfo.ProbationPeriodMonths` | integer(int32) | no |
| `JobInfo.RoleId` | string(uuid) | no |
| `Payroll.BasicSalary` | number(double) | no |
| `Payroll.EffectiveDate` | string(date-time) | no |
| `Payroll.Currency` | string | no |
| `Payroll.IncludeSocialInsurance` | boolean | no |
| `Payroll.SocialInsuranceEmployeeRate` | number(double) | no |
| `Payroll.SocialInsuranceEmployerRate` | number(double) | no |
| `Payroll.PaymentMethod` | string | no |
| `Payroll.BankInfo.BankName` | string | no |
| `Payroll.BankInfo.BankBranch` | string | no |
| `Payroll.BankInfo.AccountNumber` | string | no |
| `Payroll.BankInfo.AccountName` | string | no |
| `Payroll.BankInfo.Iban` | string | no |
| `Payroll.BankInfo.SwiftCode` | string | no |
| `Payroll.Allowances` | PayrollAllowancePayload[] | no |
| `Payroll.Deductions` | PayrollDeductionPayload[] | no |
| `Payroll.Notes` | string | no |
| `Attendance.IsActive` | boolean | no |
| `Attendance.StartTime` | string | no |
| `Attendance.EndTime` | string | no |
| `Attendance.WorkDays` | string[] | no |
| `Attendance.GracePeriodLateMinutes` | integer(int32) | no |
| `Attendance.GracePeriodEarlyLeaveMinutes` | integer(int32) | no |
| `Attendance.IsEmpty` | boolean | no |
| `Leaves.Annual` | number(double) | no |
| `Leaves.Sick` | number(double) | no |
| `Leaves.Emergency` | number(double) | no |
| `Leaves.Compensatory` | number(double) | no |
| `Documents.Types` | CreateEmployeeDocumentTypeGroup[] | no |
| `Assets.Assets` | CreateEmployeeAssetPayload[] | no |

### `GET /api/Employees/me`

### `PUT /api/Employees/me/contact`

Body (application/json): `UpdateMyContactCommand`

| Field | Type | Required |
|---|---|---|
| `phoneNumber` | string? | no |
| `mobileNumber` | string? | no |
| `addressAr` | string? | no |
| `addressEn` | string? | no |
| `emergencyContactName` | string? | no |
| `emergencyContactPhone` | string? | no |

### `GET /api/Employees/me/documents`

### `POST /api/Employees/me/documents`

Body (multipart/form-data): `object`

| Field | Type | Required |
|---|---|---|
| `DocumentType` | EmployeeDocumentType | no |
| `DocumentName` | string | no |
| `Description` | string | no |
| `ExpiryDate` | string(date-time) | no |
| `File` | string(binary) | no |

### `POST /api/Employees/me/profile-image`

Body (multipart/form-data): `object`

| Field | Type | Required |
|---|---|---|
| `ProfileImage` | string(binary) | no |

### `PUT /api/Employees/{employeeId}/job-info`

| Parameter | In | Type | Required |
|---|---|---|---|
| `employeeId` | path | string(uuid) | yes |

Body (application/json): `UpdateEmployeeJobInfoCommand`

| Field | Type | Required |
|---|---|---|
| `employeeId` | string(uuid) | no |
| `departmentId` | string(uuid) | no |
| `jobTitleId` | string(uuid) | no |
| `directManagerId` | string(uuid)? | no |
| `branchId` | string(uuid)? | no |
| `contractTypeId` | string(uuid) | no |
| `hiringDate` | string(date-time) | no |
| `probationPeriodMonths` | integer(int32) | no |
| `roleId` | string(uuid)? | no |

### `PUT /api/Employees/{employeeId}/leave-balances`

| Parameter | In | Type | Required |
|---|---|---|---|
| `employeeId` | path | string(uuid) | yes |

Body (application/json): `UpdateLeaveBalancesRequest`

| Field | Type | Required |
|---|---|---|
| `year` | integer(int32) | no |
| `leaveBalances` | UpdateLeaveBalanceItem[] | no |

### `PUT /api/Employees/{employeeId}/payroll`

| Parameter | In | Type | Required |
|---|---|---|---|
| `employeeId` | path | string(uuid) | yes |

Body (application/json): `UpdateEmployeePayrollCommand`

| Field | Type | Required |
|---|---|---|
| `employeeId` | string(uuid) | no |
| `basicSalary` | number(double) | no |
| `effectiveDate` | string(date-time) | no |
| `currency` | string? | no |
| `includeSocialInsurance` | boolean | no |
| `socialInsuranceEmployeeRate` | number(double)? | no |
| `socialInsuranceEmployerRate` | number(double)? | no |
| `paymentMethod` | string? | no |
| `bankInfo` | PayrollBankInfoPayload | no |
| `allowances` | PayrollAllowancePayload[] | no |
| `deductions` | PayrollDeductionPayload[] | no |
| `notes` | string? | no |

### `PUT /api/Employees/{employeeId}/personal-info`

| Parameter | In | Type | Required |
|---|---|---|---|
| `employeeId` | path | string(uuid) | yes |

Body (application/json): `UpdateEmployeePersonalInfoCommand`

| Field | Type | Required |
|---|---|---|
| `employeeId` | string(uuid) | no |
| `firstNameAr` | string? | no |
| `lastNameAr` | string? | no |
| `firstNameEn` | string? | no |
| `lastNameEn` | string? | no |
| `nationalId` | string? | no |
| `passportNumber` | string? | no |
| `dateOfBirth` | string(date-time) | no |
| `genderId` | string(uuid) | no |
| `maritalStatusId` | string(uuid) | no |
| `email` | string? | no |
| `phoneNumber` | string? | no |
| `mobileNumber` | string? | no |
| `addressAr` | string? | no |
| `addressEn` | string? | no |
| `city` | string? | no |
| `country` | string? | no |

### `POST /api/Employees/{employeeId}/status-profile`

| Parameter | In | Type | Required |
|---|---|---|---|
| `employeeId` | path | string(uuid) | yes |

Body (multipart/form-data): `object`

| Field | Type | Required |
|---|---|---|
| `EmployeeId` | string(uuid) | no |
| `StatusId` | string(uuid) | no |
| `StatusReason` | string | no |
| `StatusEffectiveDate` | string(date-time) | no |
| `ProfileImage` | string(binary) | no |

### `GET /api/Employees/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/Employees/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateEmployeeCommand`

| Field | Type | Required |
|---|---|---|
| `id` | string(uuid) | no |
| `firstNameAr` | string? | no |
| `lastNameAr` | string? | no |
| `firstNameEn` | string? | no |
| `lastNameEn` | string? | no |
| `passportNumber` | string? | no |
| `maritalStatusId` | string(uuid) | no |
| `email` | string? | no |
| `phoneNumber` | string? | no |
| `mobileNumber` | string? | no |
| `addressAr` | string? | no |
| `addressEn` | string? | no |
| `city` | string? | no |
| `country` | string? | no |
| `departmentId` | string(uuid) | no |
| `jobTitleId` | string(uuid) | no |
| `directManagerId` | string(uuid)? | no |
| `branchId` | string(uuid)? | no |
| `contractTypeId` | string(uuid) | no |
| `statusId` | string(uuid) | no |
| `roleId` | string(uuid)? | no |

### `DELETE /api/Employees/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `GET /api/Employees/{id}/account-settings`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/Employees/{id}/assets/sync`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `SyncEmployeeAssetsCommand`

| Field | Type | Required |
|---|---|---|
| `employeeId` | string(uuid) | no |
| `assets` | SyncAssetItem[] | no |
| `assetsToRemove` | string(uuid)[] | no |

### `PUT /api/Employees/{id}/attendance`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateEmployeeAttendanceCommand`

| Field | Type | Required |
|---|---|---|
| `employeeId` | string(uuid) | no |
| `isActive` | boolean | no |
| `startTime` | string? | no |
| `endTime` | string? | no |
| `workDays` | string[] | no |
| `gracePeriodLateMinutes` | integer(int32)? | no |
| `gracePeriodEarlyLeaveMinutes` | integer(int32)? | no |

### `GET /api/Employees/{id}/details`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |
| `attendanceRecentCount` | query | integer(int32) | no |

### `GET /api/Employees/{id}/documents`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `POST /api/Employees/{id}/documents`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (multipart/form-data): `object`

| Field | Type | Required |
|---|---|---|
| `EmployeeId` | string(uuid) | no |
| `DocumentType` | EmployeeDocumentType | no |
| `DocumentName` | string | no |
| `Description` | string | no |
| `ExpiryDate` | string(date-time) | no |
| `File` | string(binary) | no |

### `PUT /api/Employees/{id}/documents/sync`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (multipart/form-data): `object`

| Field | Type | Required |
|---|---|---|
| `EmployeeId` | string(uuid) | no |
| `Documents` | SyncDocumentItem[] | no |

### `POST /api/Employees/{id}/profile-image`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (multipart/form-data): `object`

| Field | Type | Required |
|---|---|---|
| `EmployeeId` | string(uuid) | no |
| `ProfileImage` | string(binary) | no |

### `PUT /api/Employees/{id}/roles`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateEmployeeRolesCommand`

| Field | Type | Required |
|---|---|---|
| `employeeId` | string(uuid) | no |
| `roleIds` | string(uuid)[] | no |

### `GET /api/Employees/{id}/salaries`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `POST /api/Employees/{id}/salaries`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `AddEmployeeSalaryCommand`

| Field | Type | Required |
|---|---|---|
| `employeeId` | string(uuid) | no |
| `basicSalary` | number(double) | no |
| `effectiveDate` | string(date-time) | no |
| `notes` | string? | no |

## EndOfService

### `PUT /api/end-of-service/branches/{branchId}/policy`

| Parameter | In | Type | Required |
|---|---|---|---|
| `branchId` | path | string(uuid) | yes |

Body (application/json): `SetBranchEndOfServicePolicyRequest`

| Field | Type | Required |
|---|---|---|
| `policyId` | string(uuid)? | no |

### `GET /api/end-of-service/policies`

### `POST /api/end-of-service/policies`

Body (application/json): `CreateEndOfServicePolicyRequest`

| Field | Type | Required |
|---|---|---|
| `template` | EndOfServiceTemplate | no |
| `name` | string? | no |
| `isOrganizationDefault` | boolean | no |

### `PUT /api/end-of-service/policies/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `EndOfServicePolicyDto`

| Field | Type | Required |
|---|---|---|
| `id` | string(uuid)? | no |
| `name` | string? | no |
| `templateCode` | EndOfServiceTemplate | no |
| `wageBasis` | EndOfServiceWageBasis | no |
| `dailyRateDivisor` | number(double) | no |
| `minServiceDaysForEligibility` | integer(int32) | no |
| `capInMonthsOfWage` | number(double)? | no |
| `countUnpaidSuspensionInService` | boolean | no |
| `prorateFractionalYear` | boolean | no |
| `paymentDeadlineDays` | integer(int32) | no |
| `isActive` | boolean | no |
| `isOrganizationDefault` | boolean | no |
| `requiresLegalReview` | boolean | no |
| `tiers` | EndOfServiceTier[] | no |
| `reductionRules` | EndOfServiceReductionRule[] | no |
| `reasonRules` | EndOfServiceReasonRule[] | no |
| `branchIds` | string(uuid)[] | no |

### `DELETE /api/end-of-service/policies/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `GET /api/end-of-service/templates`

## FinalSettlements

### `GET /api/final-settlements`

| Parameter | In | Type | Required |
|---|---|---|---|
| `employeeId` | query | string(uuid) | no |
| `status` | query | FinalSettlementStatus | no |

### `POST /api/final-settlements`

Body (application/json): `FinalSettlementRequest`

| Field | Type | Required |
|---|---|---|
| `employeeId` | string(uuid) | no |
| `lastWorkingDate` | string(date-time) | no |
| `reason` | SeparationReason | no |
| `assetDeductions` | AssetDeductionInput[] | no |
| `notes` | string? | no |

### `GET /api/final-settlements/my`

### `POST /api/final-settlements/preview`

Body (application/json): `FinalSettlementRequest`

| Field | Type | Required |
|---|---|---|
| `employeeId` | string(uuid) | no |
| `lastWorkingDate` | string(date-time) | no |
| `reason` | SeparationReason | no |
| `assetDeductions` | AssetDeductionInput[] | no |
| `notes` | string? | no |

### `GET /api/final-settlements/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `DELETE /api/final-settlements/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `POST /api/final-settlements/{id}/approve`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `POST /api/final-settlements/{id}/mark-paid`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `POST /api/final-settlements/{id}/override`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `OverrideFinalSettlementRequest`

| Field | Type | Required |
|---|---|---|
| `amount` | number(double)? | no |
| `reason` | string? | no |

### `GET /api/final-settlements/{id}/pdf`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

## Goals

### `GET /api/Goals`

| Parameter | In | Type | Required |
|---|---|---|---|
| `employeeId` | query | string(uuid) | no |
| `mine` | query | boolean | no |
| `statusId` | query | string(uuid) | no |
| `priorityId` | query | string(uuid) | no |
| `searchTerm` | query | string | no |
| `sortBy` | query | string | no |
| `isDescending` | query | boolean | no |
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |

### `POST /api/Goals`

Body (application/json): `CreateGoalCommand`

| Field | Type | Required |
|---|---|---|
| `employeeId` | string(uuid) | no |
| `titleAr` | string? | no |
| `titleEn` | string? | no |
| `descriptionAr` | string? | no |
| `descriptionEn` | string? | no |
| `startDate` | string(date-time) | no |
| `targetDate` | string(date-time) | no |
| `statusId` | string(uuid)? | no |
| `priorityId` | string(uuid) | no |

### `GET /api/Goals/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/Goals/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateGoalCommand`

| Field | Type | Required |
|---|---|---|
| `id` | string(uuid) | no |
| `titleAr` | string? | no |
| `titleEn` | string? | no |
| `descriptionAr` | string? | no |
| `descriptionEn` | string? | no |
| `startDate` | string(date-time) | no |
| `targetDate` | string(date-time) | no |
| `statusId` | string(uuid) | no |
| `priorityId` | string(uuid) | no |
| `progress` | integer(int32) | no |
| `completionNotes` | string? | no |

### `DELETE /api/Goals/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `POST /api/Goals/{id}/milestones`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `GoalMilestoneBody`

| Field | Type | Required |
|---|---|---|
| `titleAr` | string? | no |
| `titleEn` | string? | no |
| `dueDate` | string(date-time) | no |
| `notes` | string? | no |

### `PUT /api/Goals/{id}/milestones/{milestoneId}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |
| `milestoneId` | path | string(uuid) | yes |

Body (application/json): `GoalMilestoneBody`

| Field | Type | Required |
|---|---|---|
| `titleAr` | string? | no |
| `titleEn` | string? | no |
| `dueDate` | string(date-time) | no |
| `notes` | string? | no |

### `DELETE /api/Goals/{id}/milestones/{milestoneId}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |
| `milestoneId` | path | string(uuid) | yes |

### `PATCH /api/Goals/{id}/milestones/{milestoneId}/completion`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |
| `milestoneId` | path | string(uuid) | yes |

Body (application/json): `MilestoneCompletionBody`

| Field | Type | Required |
|---|---|---|
| `isCompleted` | boolean | no |

### `PATCH /api/Goals/{id}/progress`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `GoalProgressBody`

| Field | Type | Required |
|---|---|---|
| `progress` | integer(int32) | no |
| `completionNotes` | string? | no |

## JobTitles

### `GET /api/JobTitles`

| Parameter | In | Type | Required |
|---|---|---|---|
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |
| `searchTerm` | query | string | no |
| `sortBy` | query | string | no |
| `sortDescending` | query | boolean | no |

### `POST /api/JobTitles`

Body (application/json): `CreateJobTitleCommand`

| Field | Type | Required |
|---|---|---|
| `titleAr` | string? | no |
| `titleEn` | string? | no |
| `description` | string? | no |
| `level` | integer(int32) | no |
| `minSalary` | number(double) | no |
| `maxSalary` | number(double) | no |
| `code` | string? | no |
| `sortOrder` | integer(int32)? | no |

### `GET /api/JobTitles/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/JobTitles/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateJobTitleCommand`

| Field | Type | Required |
|---|---|---|
| `id` | string(uuid) | no |
| `titleAr` | string? | no |
| `titleEn` | string? | no |
| `description` | string? | no |
| `level` | integer(int32) | no |
| `minSalary` | number(double) | no |
| `maxSalary` | number(double) | no |

### `DELETE /api/JobTitles/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

## KPIs

### `GET /api/KPIs`

| Parameter | In | Type | Required |
|---|---|---|---|
| `searchTerm` | query | string | no |
| `category` | query | string | no |
| `jobTitleId` | query | string(uuid) | no |
| `departmentId` | query | string(uuid) | no |
| `sortBy` | query | string | no |
| `isDescending` | query | boolean | no |
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |

### `POST /api/KPIs`

Body (application/json): `CreateKPICommand`

| Field | Type | Required |
|---|---|---|
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `descriptionAr` | string? | no |
| `descriptionEn` | string? | no |
| `category` | string? | no |
| `weight` | integer(int32) | no |
| `measurementCriteria` | string? | no |
| `jobTitleId` | string(uuid)? | no |
| `departmentId` | string(uuid)? | no |

### `GET /api/KPIs/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/KPIs/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateKPICommand`

| Field | Type | Required |
|---|---|---|
| `id` | string(uuid) | no |
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `descriptionAr` | string? | no |
| `descriptionEn` | string? | no |
| `category` | string? | no |
| `weight` | integer(int32) | no |
| `measurementCriteria` | string? | no |
| `jobTitleId` | string(uuid)? | no |
| `departmentId` | string(uuid)? | no |

### `DELETE /api/KPIs/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

## LeaveBalances

### `GET /api/LeaveBalances/my-summary`

| Parameter | In | Type | Required |
|---|---|---|---|
| `year` | query | integer(int32) | no |

### `GET /api/LeaveBalances/report`

| Parameter | In | Type | Required |
|---|---|---|---|
| `year` | query | integer(int32) | no |
| `employeeId` | query | string(uuid) | no |
| `departmentId` | query | string(uuid) | no |
| `vacationTypeId` | query | string(uuid) | no |
| `status` | query | EmployeeRequestStatus | no |
| `searchTerm` | query | string | no |
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |
| `sortBy` | query | string | no |
| `sortDescending` | query | boolean | no |

### `GET /api/LeaveBalances/{employeeId}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `employeeId` | path | string(uuid) | yes |
| `vacationTypeId` | query | string(uuid) | no |
| `fromYear` | query | integer(int32) | no |
| `toYear` | query | integer(int32) | no |
| `includeTransactions` | query | boolean | no |

### `POST /api/LeaveBalances/{employeeId}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `employeeId` | path | string(uuid) | yes |

Body (application/json): `UpsertLeaveBalancesRequest`

| Field | Type | Required |
|---|---|---|
| `year` | integer(int32) | no |
| `allocations` | LeaveBalanceAllocationPayload[] | no |

### `GET /api/LeaveBalances/{employeeId}/summary`

| Parameter | In | Type | Required |
|---|---|---|---|
| `employeeId` | path | string(uuid) | yes |
| `year` | query | integer(int32) | no |

## Loans

### `GET /api/Loans`

| Parameter | In | Type | Required |
|---|---|---|---|
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |
| `employeeId` | query | string(uuid) | no |
| `isActive` | query | boolean | no |
| `searchTerm` | query | string | no |
| `sortBy` | query | string | no |
| `sortDescending` | query | boolean | no |

### `POST /api/Loans`

Body (application/json): `CreateLoanCommand`

| Field | Type | Required |
|---|---|---|
| `employeeId` | string(uuid) | no |
| `loanName` | string? | no |
| `totalAmount` | number(double) | no |
| `monthlyDeduction` | number(double) | no |
| `installmentMonths` | integer(int32) | no |
| `startDate` | string(date-time) | no |
| `isActive` | boolean | no |
| `endDate` | string(date-time)? | no |
| `notes` | string? | no |

### `GET /api/Loans/pending-disbursements`

| Parameter | In | Type | Required |
|---|---|---|---|
| `month` | query | integer(int32) | no |
| `year` | query | integer(int32) | no |

### `GET /api/Loans/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/Loans/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateLoanCommand`

| Field | Type | Required |
|---|---|---|
| `id` | string(uuid) | no |
| `employeeId` | string(uuid) | no |
| `loanName` | string? | no |
| `totalAmount` | number(double) | no |
| `remainingAmount` | number(double) | no |
| `monthlyDeduction` | number(double) | no |
| `installmentMonths` | integer(int32) | no |
| `startDate` | string(date-time) | no |
| `endDate` | string(date-time)? | no |
| `isActive` | boolean | no |
| `notes` | string? | no |

### `DELETE /api/Loans/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `POST /api/Loans/{id}/close`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `CloseLoanBody`

| Field | Type | Required |
|---|---|---|
| `reason` | string? | no |

## Lookups

### `GET /api/Lookups/attendance-correction-types`

| Parameter | In | Type | Required |
|---|---|---|---|
| `includeInactive` | query | boolean | no |

### `GET /api/Lookups/attendance-statuses`

### `GET /api/Lookups/branches`

### `GET /api/Lookups/contract-types`

### `GET /api/Lookups/countries`

### `GET /api/Lookups/departments`

### `GET /api/Lookups/directmanagers`

### `GET /api/Lookups/employee-statuses`

### `GET /api/Lookups/employees`

| Parameter | In | Type | Required |
|---|---|---|---|
| `branchId` | query | string(uuid) | no |

### `GET /api/Lookups/feedback-types`

| Parameter | In | Type | Required |
|---|---|---|---|
| `includeInactive` | query | boolean | no |

### `GET /api/Lookups/genders`

### `GET /api/Lookups/goal-priorities`

### `GET /api/Lookups/goal-statuses`

### `GET /api/Lookups/invoice-statuses`

### `GET /api/Lookups/job-titles`

### `GET /api/Lookups/marital-statuses`

### `GET /api/Lookups/miscellaneous-types`

| Parameter | In | Type | Required |
|---|---|---|---|
| `includeInactive` | query | boolean | no |

### `GET /api/Lookups/overtime-types`

| Parameter | In | Type | Required |
|---|---|---|---|
| `includeInactive` | query | boolean | no |

### `GET /api/Lookups/payroll-statuses`

### `GET /api/Lookups/permission-types`

| Parameter | In | Type | Required |
|---|---|---|---|
| `includeInactive` | query | boolean | no |

### `GET /api/Lookups/personal-types`

| Parameter | In | Type | Required |
|---|---|---|---|
| `includeInactive` | query | boolean | no |

### `GET /api/Lookups/request-types`

| Parameter | In | Type | Required |
|---|---|---|---|
| `includeInactive` | query | boolean | no |

### `GET /api/Lookups/review-statuses`

### `GET /api/Lookups/review-types`

### `GET /api/Lookups/roles`

### `GET /api/Lookups/training-types`

| Parameter | In | Type | Required |
|---|---|---|---|
| `includeInactive` | query | boolean | no |

### `GET /api/Lookups/vacation-types`

| Parameter | In | Type | Required |
|---|---|---|---|
| `includeInactive` | query | boolean | no |

## Notifications

### `GET /api/Notifications`

| Parameter | In | Type | Required |
|---|---|---|---|
| `unreadOnly` | query | boolean | no |
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |

### `POST /api/Notifications/read-all`

### `GET /api/Notifications/unread-count`

### `POST /api/Notifications/{id}/read`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

## Organizations

### `GET /api/Organizations`

| Parameter | In | Type | Required |
|---|---|---|---|
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |
| `searchTerm` | query | string | no |

### `GET /api/Organizations/dashboard/org-admin`

| Parameter | In | Type | Required |
|---|---|---|---|
| `date` | query | string(date-time) | no |
| `employeePageNumber` | query | integer(int32) | no |
| `employeePageSize` | query | integer(int32) | no |
| `searchTerm` | query | string | no |
| `recentAttendanceCount` | query | integer(int32) | no |
| `recentLeaveHistoryCount` | query | integer(int32) | no |
| `recentLeaveRequestsCount` | query | integer(int32) | no |

### `GET /api/Organizations/dashboard/super-admin-billing`

### `POST /api/Organizations/full`

Body (application/json): `CreateOrganizationFullCommand`

| Field | Type | Required |
|---|---|---|
| `organization` | OrganizationProfileInput | no |
| `branches` | BranchFullInput[] | no |
| `departments` | DepartmentInput[] | no |
| `jobTitles` | JobTitleInput[] | no |
| `adminUser` | OrganizationAdminUserInput | no |
| `hrManagerUser` | OrganizationHrManagerUserInput | no |

### `GET /api/Organizations/invoices/collection`

| Parameter | In | Type | Required |
|---|---|---|---|
| `isCollected` | query | boolean | no |

### `POST /api/Organizations/invoices/generate-monthly`

Body (application/json): `GenerateMonthlyInvoicesRequest`

| Field | Type | Required |
|---|---|---|
| `year` | integer(int32)? | no |
| `month` | integer(int32)? | no |
| `dueInDays` | integer(int32)? | no |

### `GET /api/Organizations/invoices/super-admin`

### `PUT /api/Organizations/invoices/{invoiceId}/collect`

| Parameter | In | Type | Required |
|---|---|---|---|
| `invoiceId` | path | string(uuid) | yes |

Body (application/json): `CollectInvoiceRequest`

| Field | Type | Required |
|---|---|---|
| `paymentMethod` | string? | no |
| `paymentReference` | string? | no |
| `paidDate` | string(date-time)? | no |
| `notes` | string? | no |
| `amount` | number(double)? | no |

### `GET /api/Organizations/subscription-plans`

| Parameter | In | Type | Required |
|---|---|---|---|
| `includeInactive` | query | boolean | no |

### `POST /api/Organizations/subscription-plans`

Body (application/json): `UpsertSubscriptionPlanRequest`

| Field | Type | Required |
|---|---|---|
| `code` | string? | no |
| `nameEn` | string? | no |
| `nameAr` | string? | no |
| `descriptionEn` | string? | no |
| `descriptionAr` | string? | no |
| `pricePerEmployeeMonthly` | number(double) | no |
| `pricePerEmployeeAnnual` | number(double) | no |
| `currency` | string? | no |
| `maxEmployees` | integer(int32) | no |
| `maxStorageGB` | integer(int32) | no |
| `maxDepartments` | integer(int32) | no |
| `allowBiometricIntegration` | boolean | no |
| `allowPayrollModule` | boolean | no |
| `allowPerformanceModule` | boolean | no |
| `allowCustomReports` | boolean | no |
| `allowAPIAccess` | boolean | no |
| `trialDays` | integer(int32) | no |
| `isActive` | boolean | no |
| `displayOrder` | integer(int32) | no |

### `PUT /api/Organizations/subscription-plans/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpsertSubscriptionPlanRequest`

| Field | Type | Required |
|---|---|---|
| `code` | string? | no |
| `nameEn` | string? | no |
| `nameAr` | string? | no |
| `descriptionEn` | string? | no |
| `descriptionAr` | string? | no |
| `pricePerEmployeeMonthly` | number(double) | no |
| `pricePerEmployeeAnnual` | number(double) | no |
| `currency` | string? | no |
| `maxEmployees` | integer(int32) | no |
| `maxStorageGB` | integer(int32) | no |
| `maxDepartments` | integer(int32) | no |
| `allowBiometricIntegration` | boolean | no |
| `allowPayrollModule` | boolean | no |
| `allowPerformanceModule` | boolean | no |
| `allowCustomReports` | boolean | no |
| `allowAPIAccess` | boolean | no |
| `trialDays` | integer(int32) | no |
| `isActive` | boolean | no |
| `displayOrder` | integer(int32) | no |

### `GET /api/Organizations/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/Organizations/{id}/branches`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateBranchesRequest`

| Field | Type | Required |
|---|---|---|
| `branches` | BranchUpdateInput[] | no |

### `PUT /api/Organizations/{id}/company-info`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateCompanyInfoRequest`

| Field | Type | Required |
|---|---|---|
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `industry` | string? | no |
| `logoUrl` | string? | no |
| `commercialRegistrationNumber` | string? | no |
| `taxRegistrationNumber` | string? | no |
| `legalEntityType` | string? | no |
| `email` | string? | no |
| `phoneNumber` | string? | no |
| `secondaryPhoneNumber` | string? | no |
| `website` | string? | no |
| `addressAr` | string? | no |
| `addressEn` | string? | no |
| `city` | string? | no |
| `country` | string? | no |
| `postalCode` | string? | no |
| `timeZone` | string? | no |
| `currency` | string? | no |
| `weekStartDay` | string? | no |
| `defaultLanguage` | string? | no |

### `GET /api/Organizations/{id}/full`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/Organizations/{id}/structure`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateStructureRequest`

| Field | Type | Required |
|---|---|---|
| `departments` | DepartmentUpdateInput[] | no |
| `jobTitles` | JobTitleUpdateInput[] | no |

### `PUT /api/Organizations/{id}/subscription`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateSubscriptionRequest`

| Field | Type | Required |
|---|---|---|
| `subscriptionPlanId` | string(uuid) | no |
| `subscriptionStartDate` | string(date-time)? | no |
| `subscriptionEndDate` | string(date-time)? | no |
| `billingCycle` | string? | no |

### `PUT /api/Organizations/{organizationId}/branches/{branchId}/holidays`

| Parameter | In | Type | Required |
|---|---|---|---|
| `organizationId` | path | string(uuid) | yes |
| `branchId` | path | string(uuid) | yes |

Body (application/json): `UpdateHolidaysRequest`

| Field | Type | Required |
|---|---|---|
| `holidays` | HolidayUpdateInput[] | no |

### `PUT /api/Organizations/{organizationId}/branches/{branchId}/work-schedules`

| Parameter | In | Type | Required |
|---|---|---|---|
| `organizationId` | path | string(uuid) | yes |
| `branchId` | path | string(uuid) | yes |

Body (application/json): `UpdateWorkSchedulesRequest`

| Field | Type | Required |
|---|---|---|
| `schedules` | WorkScheduleUpdateInput[] | no |

### `GET /api/Organizations/{organizationId}/payroll-settings`

| Parameter | In | Type | Required |
|---|---|---|---|
| `organizationId` | path | string(uuid) | yes |

### `PUT /api/Organizations/{organizationId}/payroll-settings`

| Parameter | In | Type | Required |
|---|---|---|---|
| `organizationId` | path | string(uuid) | yes |

Body (application/json): `UpsertPayrollSettingsRequest`

| Field | Type | Required |
|---|---|---|
| `cycleType` | PayCycleType | no |
| `customCutoffStartDay` | integer(int32)? | no |
| `customCutoffEndDay` | integer(int32)? | no |
| `anchorDate` | string(date)? | no |
| `notes` | string? | no |
| `deductAbsence` | boolean? | no |
| `deductLateness` | boolean? | no |

## Payroll

### `GET /api/Payroll/bank-export-profiles`

### `POST /api/Payroll/bank-export-profiles`

Body (application/json): `CreateBankExportProfileCommand`

| Field | Type | Required |
|---|---|---|
| `profileName` | string? | no |
| `bankName` | string? | no |
| `companyAccountNumber` | string? | no |
| `companyAccountName` | string? | no |
| `currency` | string? | no |
| `bicCode` | string? | no |
| `narrative` | string? | no |
| `isDefault` | boolean | no |

### `PUT /api/Payroll/bank-export-profiles/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateBankExportProfileCommand`

| Field | Type | Required |
|---|---|---|
| `id` | string(uuid) | no |
| `profileName` | string? | no |
| `bankName` | string? | no |
| `companyAccountNumber` | string? | no |
| `companyAccountName` | string? | no |
| `currency` | string? | no |
| `bicCode` | string? | no |
| `narrative` | string? | no |
| `isDefault` | boolean | no |

### `DELETE /api/Payroll/bank-export-profiles/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `POST /api/Payroll/bank-export-profiles/{id}/template`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (multipart/form-data): `object`

| Field | Type | Required |
|---|---|---|
| `templateFile` | string(binary) | no |

### `DELETE /api/Payroll/delete-payslips`

| Parameter | In | Type | Required |
|---|---|---|---|
| `month` | query | integer(int32) | no |
| `year` | query | integer(int32) | no |
| `employeeId` | query | string(uuid) | no |
| `periodStartDate` | query | string(date-time) | no |

### `POST /api/Payroll/employees/{employeeId}/configuration`

| Parameter | In | Type | Required |
|---|---|---|---|
| `employeeId` | path | string(uuid) | yes |

Body (application/json): `ConfigureEmployeePayrollCommand`

| Field | Type | Required |
|---|---|---|
| `employeeId` | string(uuid) | no |
| `basicSalary` | number(double) | no |
| `effectiveDate` | string(date-time) | no |
| `currency` | string? | no |
| `includeSocialInsurance` | boolean | no |
| `socialInsuranceEmployeeRate` | number(double)? | no |
| `socialInsuranceEmployerRate` | number(double)? | no |
| `paymentMethod` | string? | no |
| `bankInfo` | PayrollBankInfoPayload | no |
| `allowances` | PayrollAllowancePayload[] | no |
| `deductions` | PayrollDeductionPayload[] | no |
| `notes` | string? | no |
| `overtimeMultiplier` | number(double)? | no |

### `GET /api/Payroll/employees/{employeeId}/transfer-method`

| Parameter | In | Type | Required |
|---|---|---|---|
| `employeeId` | path | string(uuid) | yes |
| `year` | query | integer(int32) | no |
| `month` | query | integer(int32) | no |

### `GET /api/Payroll/export-bank-file`

| Parameter | In | Type | Required |
|---|---|---|---|
| `month` | query | integer(int32) | no |
| `year` | query | integer(int32) | no |
| `profileId` | query | string(uuid) | no |

### `POST /api/Payroll/generate-payslips`

Body (application/json): `GeneratePayslipsCommand`

| Field | Type | Required |
|---|---|---|
| `month` | integer(int32) | no |
| `year` | integer(int32) | no |
| `employeeId` | string(uuid)? | no |
| `updateExisting` | boolean | no |
| `periodStartDate` | string(date-time)? | no |

### `GET /api/Payroll/history`

| Parameter | In | Type | Required |
|---|---|---|---|
| `employeeId` | query | string(uuid) | no |
| `year` | query | integer(int32) | no |
| `month` | query | integer(int32) | no |
| `isPaid` | query | boolean | no |
| `fromDate` | query | string(date-time) | no |
| `toDate` | query | string(date-time) | no |
| `sortBy` | query | string | no |
| `sortDescending` | query | boolean | no |
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |

### `POST /api/Payroll/mark-as-paid`

Body (application/json): `MarkPayslipsAsPaidCommand`

| Field | Type | Required |
|---|---|---|
| `month` | integer(int32) | no |
| `year` | integer(int32) | no |
| `payslipIds` | string(uuid)[] | no |

### `GET /api/Payroll/my-loans`

| Parameter | In | Type | Required |
|---|---|---|---|
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |

### `GET /api/Payroll/my-loans/{loanId}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `loanId` | path | string(uuid) | yes |

### `GET /api/Payroll/my-net-salary`

| Parameter | In | Type | Required |
|---|---|---|---|
| `year` | query | integer(int32) | no |
| `month` | query | integer(int32) | no |

### `GET /api/Payroll/my-payment-details`

| Parameter | In | Type | Required |
|---|---|---|---|
| `year` | query | integer(int32) | no |
| `month` | query | integer(int32) | no |

### `GET /api/Payroll/my-payslips`

| Parameter | In | Type | Required |
|---|---|---|---|
| `year` | query | integer(int32) | no |
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |

### `GET /api/Payroll/my-payslips/{payslipId}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `payslipId` | path | string(uuid) | yes |

### `GET /api/Payroll/my-salary-breakdown`

| Parameter | In | Type | Required |
|---|---|---|---|
| `year` | query | integer(int32) | no |
| `month` | query | integer(int32) | no |

### `GET /api/Payroll/overview`

| Parameter | In | Type | Required |
|---|---|---|---|
| `month` | query | integer(int32) | no |
| `year` | query | integer(int32) | no |
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |
| `departmentId` | query | string(uuid) | no |
| `branchId` | query | string(uuid) | no |
| `status` | query | string | no |
| `searchTerm` | query | string | no |
| `sortBy` | query | string | no |
| `sortDescending` | query | boolean | no |

### `GET /api/Payroll/pay-periods`

| Parameter | In | Type | Required |
|---|---|---|---|
| `month` | query | integer(int32) | no |
| `year` | query | integer(int32) | no |

### `GET /api/Payroll/payroll-history`

| Parameter | In | Type | Required |
|---|---|---|---|
| `year` | query | integer(int32) | no |
| `month` | query | integer(int32) | no |
| `employeeId` | query | string(uuid) | no |
| `departmentId` | query | string(uuid) | no |
| `isPaid` | query | boolean | no |
| `searchTerm` | query | string | no |
| `sortBy` | query | string | no |
| `sortDescending` | query | boolean | no |
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |

### `GET /api/Payroll/payslips`

| Parameter | In | Type | Required |
|---|---|---|---|
| `month` | query | integer(int32) | no |
| `year` | query | integer(int32) | no |
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |
| `employeeId` | query | string(uuid) | no |
| `departmentId` | query | string(uuid) | no |
| `isPaid` | query | boolean | no |
| `searchTerm` | query | string | no |
| `sortBy` | query | string | no |
| `sortDescending` | query | boolean | no |

### `GET /api/Payroll/payslips/{payslipId}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `payslipId` | path | string(uuid) | yes |

### `GET /api/Payroll/payslips/{payslipId}/pdf`

| Parameter | In | Type | Required |
|---|---|---|---|
| `payslipId` | path | string(uuid) | yes |

### `GET /api/Payroll/summary`

| Parameter | In | Type | Required |
|---|---|---|---|
| `year` | query | integer(int32) | no |
| `month` | query | integer(int32) | no |

## PerformanceReviews

### `GET /api/PerformanceReviews`

| Parameter | In | Type | Required |
|---|---|---|---|
| `employeeId` | query | string(uuid) | no |
| `mine` | query | boolean | no |
| `stage` | query | string | no |
| `searchTerm` | query | string | no |
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |

### `POST /api/PerformanceReviews`

Body (application/json): `CreateReviewCommand`

| Field | Type | Required |
|---|---|---|
| `employeeId` | string(uuid) | no |
| `reviewTypeId` | string(uuid) | no |
| `reviewPeriodStart` | string(date-time) | no |
| `reviewPeriodEnd` | string(date-time) | no |
| `strengthsAr` | string? | no |
| `strengthsEn` | string? | no |
| `weaknessesAr` | string? | no |
| `weaknessesEn` | string? | no |
| `improvementAreasAr` | string? | no |
| `improvementAreasEn` | string? | no |
| `commentsAr` | string? | no |
| `commentsEn` | string? | no |

### `GET /api/PerformanceReviews/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/PerformanceReviews/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateReviewCommand`

| Field | Type | Required |
|---|---|---|
| `id` | string(uuid) | no |
| `reviewTypeId` | string(uuid) | no |
| `reviewPeriodStart` | string(date-time) | no |
| `reviewPeriodEnd` | string(date-time) | no |
| `overallRating` | number(double)? | no |
| `strengthsAr` | string? | no |
| `strengthsEn` | string? | no |
| `weaknessesAr` | string? | no |
| `weaknessesEn` | string? | no |
| `improvementAreasAr` | string? | no |
| `improvementAreasEn` | string? | no |
| `commentsAr` | string? | no |
| `commentsEn` | string? | no |

### `DELETE /api/PerformanceReviews/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `POST /api/PerformanceReviews/{id}/acknowledge`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `AcknowledgeBody`

| Field | Type | Required |
|---|---|---|
| `employeeComments` | string? | no |

### `DELETE /api/PerformanceReviews/{id}/kpi-evaluations/{evaluationId}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |
| `evaluationId` | path | string(uuid) | yes |

### `PUT /api/PerformanceReviews/{id}/kpi-evaluations/{kpiId}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |
| `kpiId` | path | string(uuid) | yes |

Body (application/json): `KpiRatingBody`

| Field | Type | Required |
|---|---|---|
| `rating` | number(double) | no |
| `comments` | string? | no |
| `evidence` | string? | no |

### `POST /api/PerformanceReviews/{id}/submit`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

## RequestSettings

### `GET /api/request-settings/types`

### `PUT /api/request-settings/types`

Body (application/json): `UpdateTenantRequestTypeSettingsCommand`

| Field | Type | Required |
|---|---|---|
| `types` | TenantRequestTypeSettingInput[] | no |

## RequestTypes

### `GET /api/RequestTypes/attendance-correction`

| Parameter | In | Type | Required |
|---|---|---|---|
| `isActive` | query | boolean | no |
| `searchTerm` | query | string | no |

### `POST /api/RequestTypes/attendance-correction`

Body (application/json): `CreateAttendanceCorrectionTypeDto`

| Field | Type | Required |
|---|---|---|
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `description` | string? | no |
| `requiresManagerApproval` | boolean | no |
| `requireAttachment` | boolean | no |
| `isActive` | boolean | no |
| `sortOrder` | integer(int32) | no |

### `GET /api/RequestTypes/attendance-correction/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/RequestTypes/attendance-correction/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateAttendanceCorrectionTypeDto`

| Field | Type | Required |
|---|---|---|
| `id` | string(uuid) | no |
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `description` | string? | no |
| `requiresManagerApproval` | boolean | no |
| `requireAttachment` | boolean | no |
| `isActive` | boolean | no |
| `sortOrder` | integer(int32) | no |

### `DELETE /api/RequestTypes/attendance-correction/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `GET /api/RequestTypes/feedback`

| Parameter | In | Type | Required |
|---|---|---|---|
| `isActive` | query | boolean | no |
| `searchTerm` | query | string | no |

### `POST /api/RequestTypes/feedback`

Body (application/json): `CreateFeedbackTypeDto`

| Field | Type | Required |
|---|---|---|
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `description` | string? | no |
| `isAnonymousAllowed` | boolean | no |
| `requiresManagerApproval` | boolean | no |
| `requireAttachment` | boolean | no |
| `isActive` | boolean | no |
| `sortOrder` | integer(int32) | no |

### `GET /api/RequestTypes/feedback/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/RequestTypes/feedback/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateFeedbackTypeDto`

| Field | Type | Required |
|---|---|---|
| `id` | string(uuid) | no |
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `description` | string? | no |
| `isAnonymousAllowed` | boolean | no |
| `requiresManagerApproval` | boolean | no |
| `requireAttachment` | boolean | no |
| `isActive` | boolean | no |
| `sortOrder` | integer(int32) | no |

### `DELETE /api/RequestTypes/feedback/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `GET /api/RequestTypes/master`

| Parameter | In | Type | Required |
|---|---|---|---|
| `includeInactive` | query | boolean | no |

### `POST /api/RequestTypes/master`

Body (application/json): `CreateRequestTypeMasterDto`

| Field | Type | Required |
|---|---|---|
| `code` | string? | no |
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `description` | string? | no |
| `isActive` | boolean | no |
| `sortOrder` | integer(int32) | no |
| `requireAttachment` | boolean | no |

### `GET /api/RequestTypes/master/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/RequestTypes/master/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateRequestTypeMasterDto`

| Field | Type | Required |
|---|---|---|
| `id` | string(uuid) | no |
| `code` | string? | no |
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `description` | string? | no |
| `isActive` | boolean | no |
| `sortOrder` | integer(int32) | no |
| `requireAttachment` | boolean | no |

### `DELETE /api/RequestTypes/master/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `GET /api/RequestTypes/miscellaneous`

| Parameter | In | Type | Required |
|---|---|---|---|
| `isActive` | query | boolean | no |
| `searchTerm` | query | string | no |

### `POST /api/RequestTypes/miscellaneous`

Body (application/json): `CreateMiscellaneousTypeDto`

| Field | Type | Required |
|---|---|---|
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `description` | string? | no |
| `requiresManagerApproval` | boolean | no |
| `requireAttachment` | boolean | no |
| `isActive` | boolean | no |
| `sortOrder` | integer(int32) | no |

### `GET /api/RequestTypes/miscellaneous/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/RequestTypes/miscellaneous/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateMiscellaneousTypeDto`

| Field | Type | Required |
|---|---|---|
| `id` | string(uuid) | no |
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `description` | string? | no |
| `requiresManagerApproval` | boolean | no |
| `requireAttachment` | boolean | no |
| `isActive` | boolean | no |
| `sortOrder` | integer(int32) | no |

### `DELETE /api/RequestTypes/miscellaneous/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `GET /api/RequestTypes/overtime`

| Parameter | In | Type | Required |
|---|---|---|---|
| `isActive` | query | boolean | no |
| `searchTerm` | query | string | no |

### `POST /api/RequestTypes/overtime`

Body (application/json): `CreateOvertimeTypeDto`

| Field | Type | Required |
|---|---|---|
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `description` | string? | no |
| `defaultMultiplier` | number(double) | no |
| `maxHoursPerDay` | number(double)? | no |
| `requiresManagerApproval` | boolean | no |
| `requireAttachment` | boolean | no |
| `isActive` | boolean | no |
| `sortOrder` | integer(int32) | no |

### `GET /api/RequestTypes/overtime/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/RequestTypes/overtime/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateOvertimeTypeDto`

| Field | Type | Required |
|---|---|---|
| `id` | string(uuid) | no |
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `description` | string? | no |
| `defaultMultiplier` | number(double) | no |
| `maxHoursPerDay` | number(double)? | no |
| `requiresManagerApproval` | boolean | no |
| `requireAttachment` | boolean | no |
| `isActive` | boolean | no |
| `sortOrder` | integer(int32) | no |

### `DELETE /api/RequestTypes/overtime/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `GET /api/RequestTypes/permission`

| Parameter | In | Type | Required |
|---|---|---|---|
| `isActive` | query | boolean | no |
| `searchTerm` | query | string | no |

### `POST /api/RequestTypes/permission`

Body (application/json): `CreatePermissionTypeDto`

| Field | Type | Required |
|---|---|---|
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `description` | string? | no |
| `requiresManagerApproval` | boolean | no |
| `requireAttachment` | boolean | no |
| `isActive` | boolean | no |
| `sortOrder` | integer(int32) | no |

### `GET /api/RequestTypes/permission/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/RequestTypes/permission/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdatePermissionTypeDto`

| Field | Type | Required |
|---|---|---|
| `id` | string(uuid) | no |
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `description` | string? | no |
| `requiresManagerApproval` | boolean | no |
| `requireAttachment` | boolean | no |
| `isActive` | boolean | no |
| `sortOrder` | integer(int32) | no |

### `DELETE /api/RequestTypes/permission/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `GET /api/RequestTypes/personal`

| Parameter | In | Type | Required |
|---|---|---|---|
| `isActive` | query | boolean | no |
| `searchTerm` | query | string | no |

### `POST /api/RequestTypes/personal`

Body (application/json): `CreatePersonalTypeDto`

| Field | Type | Required |
|---|---|---|
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `description` | string? | no |
| `requiresManagerApproval` | boolean | no |
| `requireAttachment` | boolean | no |
| `isActive` | boolean | no |
| `sortOrder` | integer(int32) | no |

### `GET /api/RequestTypes/personal/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/RequestTypes/personal/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdatePersonalTypeDto`

| Field | Type | Required |
|---|---|---|
| `id` | string(uuid) | no |
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `description` | string? | no |
| `requiresManagerApproval` | boolean | no |
| `requireAttachment` | boolean | no |
| `isActive` | boolean | no |
| `sortOrder` | integer(int32) | no |

### `DELETE /api/RequestTypes/personal/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `GET /api/RequestTypes/training`

| Parameter | In | Type | Required |
|---|---|---|---|
| `isActive` | query | boolean | no |
| `searchTerm` | query | string | no |

### `POST /api/RequestTypes/training`

Body (application/json): `CreateTrainingTypeDto`

| Field | Type | Required |
|---|---|---|
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `description` | string? | no |
| `requiresManagerApproval` | boolean | no |
| `requireAttachment` | boolean | no |
| `isActive` | boolean | no |
| `sortOrder` | integer(int32) | no |

### `GET /api/RequestTypes/training/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/RequestTypes/training/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateTrainingTypeDto`

| Field | Type | Required |
|---|---|---|
| `id` | string(uuid) | no |
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `description` | string? | no |
| `requiresManagerApproval` | boolean | no |
| `requireAttachment` | boolean | no |
| `isActive` | boolean | no |
| `sortOrder` | integer(int32) | no |

### `DELETE /api/RequestTypes/training/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `GET /api/RequestTypes/vacation`

| Parameter | In | Type | Required |
|---|---|---|---|
| `isActive` | query | boolean | no |
| `searchTerm` | query | string | no |

### `POST /api/RequestTypes/vacation`

Body (application/json): `CreateVacationTypeDto`

| Field | Type | Required |
|---|---|---|
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `description` | string? | no |
| `isPaid` | boolean | no |
| `requiresManagerApproval` | boolean | no |
| `requireAttachment` | boolean | no |
| `isActive` | boolean | no |
| `sortOrder` | integer(int32) | no |
| `maxDaysPerYear` | integer(int32)? | no |
| `maxCarryOverDays` | integer(int32)? | no |

### `GET /api/RequestTypes/vacation/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/RequestTypes/vacation/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateVacationTypeDto`

| Field | Type | Required |
|---|---|---|
| `id` | string(uuid) | no |
| `nameAr` | string? | no |
| `nameEn` | string? | no |
| `description` | string? | no |
| `isPaid` | boolean | no |
| `requiresManagerApproval` | boolean | no |
| `requireAttachment` | boolean | no |
| `isActive` | boolean | no |
| `sortOrder` | integer(int32) | no |
| `maxDaysPerYear` | integer(int32)? | no |
| `maxCarryOverDays` | integer(int32)? | no |

### `DELETE /api/RequestTypes/vacation/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

## TaxTables

### `GET /api/TaxTables`

| Parameter | In | Type | Required |
|---|---|---|---|
| `countryId` | query | string(uuid) | no |
| `year` | query | integer(int32) | no |

### `PUT /api/TaxTables/{countryId}/{year}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `countryId` | path | string(uuid) | yes |
| `year` | path | integer(int32) | yes |

Body (application/json): `UpsertTaxYearRequest`

| Field | Type | Required |
|---|---|---|
| `annualPersonalExemption` | number(double) | no |
| `bands` | TaxBandDto[] | no |
| `isActive` | boolean | no |
| `description` | string? | no |

### `PUT /api/TaxTables/{countryId}/{year}/social-insurance`

| Parameter | In | Type | Required |
|---|---|---|---|
| `countryId` | path | string(uuid) | yes |
| `year` | path | integer(int32) | yes |

Body (application/json): `UpsertSocialInsuranceRequest`

| Field | Type | Required |
|---|---|---|
| `employeeRate` | number(double) | no |
| `employerRate` | number(double) | no |
| `minMonthlyInsurableWage` | number(double) | no |
| `maxMonthlyInsurableWage` | number(double) | no |
| `isActive` | boolean | no |
| `description` | string? | no |

## Users

### `GET /api/Users`

| Parameter | In | Type | Required |
|---|---|---|---|
| `pageNumber` | query | integer(int32) | no |
| `pageSize` | query | integer(int32) | no |
| `searchTerm` | query | string | no |
| `isActive` | query | boolean | no |
| `branchId` | query | string(uuid) | no |
| `roleId` | query | string(uuid) | no |
| `sortBy` | query | string | no |
| `sortDescending` | query | boolean | no |

### `POST /api/Users`

Body (application/json): `CreateUserWithBranchRolesCommand`

| Field | Type | Required |
|---|---|---|
| `email` | string? | no |
| `fullName` | string? | no |
| `password` | string? | no |
| `userName` | string? | no |
| `organizationId` | string(uuid)? | no |
| `branchRoles` | BranchRoleAssignment[] | no |

### `POST /api/Users/flag-derived-passwords`

### `GET /api/Users/me/account-settings`

### `POST /api/Users/me/change-password`

Body (application/json): `ChangeMyPasswordCommand`

| Field | Type | Required |
|---|---|---|
| `currentPassword` | string? | no |
| `newPassword` | string? | no |

### `GET /api/Users/me/roles`

### `GET /api/Users/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/Users/{id}`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateUserCommand`

| Field | Type | Required |
|---|---|---|
| `id` | string(uuid) | no |
| `fullName` | string? | no |
| `userName` | string? | no |
| `isActive` | boolean? | no |

### `GET /api/Users/{id}/account-settings`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `PUT /api/Users/{id}/account-settings`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `UpdateAccountSettingsCommand`

| Field | Type | Required |
|---|---|---|
| `userId` | string(uuid) | no |
| `userName` | string? | no |
| `accountStatus` | string? | no |
| `workEmail` | string? | no |

### `POST /api/Users/{id}/activate`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `POST /api/Users/{id}/deactivate`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

### `POST /api/Users/{id}/reset-password`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `ResetUserPasswordCommand`

| Field | Type | Required |
|---|---|---|
| `userId` | string(uuid) | no |
| `newPassword` | string? | no |
| `sendEmail` | boolean | no |

### `PUT /api/Users/{id}/roles`

| Parameter | In | Type | Required |
|---|---|---|---|
| `id` | path | string(uuid) | yes |

Body (application/json): `ChangeUserRoleCommand`

| Field | Type | Required |
|---|---|---|
| `userId` | string(uuid) | no |
| `branchId` | string(uuid) | no |
| `roleIds` | string(uuid)[] | no |
