using System.Security.Cryptography;
using System.Text;
using ErrorOr;
using HrSystem.Application.Common.Security;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Domain.Entities.Attendance;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Attendance.Devices;

public sealed record AttendanceDeviceDto(
    Guid Id, Guid BranchId, string Name, string KeyPrefix, bool IsActive, DateTimeOffset? LastUsedAt, DateTimeOffset CreatedDate);

/// <summary>The API key is in this response only; the server keeps its hash.</summary>
public sealed record RegisteredAttendanceDeviceDto(AttendanceDeviceDto Device, string ApiKey);

public sealed record DevicePunchResult(Guid AttendanceId, string EmployeeCode, AttendancePunchType PunchType, DateTime LocalTime);

internal static class DeviceKeys
{
    public const string Prefix = "hrd_";

    public static string NewKey() =>
        Prefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');

    public static string Hash(string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.Trim())));

    public static AttendanceDeviceDto ToDto(AttendanceDevice d) =>
        new(d.Id, d.BranchId ?? Guid.Empty, d.Name, d.KeyPrefix, d.IsActive, d.LastUsedAt, d.CreatedDate);
}

// ── List ─────────────────────────────────────────────────────

public sealed record GetAttendanceDevicesQuery(Guid? BranchId) : IRequest<ErrorOr<List<AttendanceDeviceDto>>>;

public sealed class GetAttendanceDevicesQueryHandler(ApplicationDbContext context)
    : IRequestHandler<GetAttendanceDevicesQuery, ErrorOr<List<AttendanceDeviceDto>>>
{
    public async Task<ErrorOr<List<AttendanceDeviceDto>>> Handle(GetAttendanceDevicesQuery request, CancellationToken cancellationToken)
    {
        var branchId = request.BranchId ?? (BranchGuard.IsOrganizationWide ? null : CurrentUser.BranchId);
        var guard = BranchGuard.EnsureOwnBranch(branchId);
        if (guard.IsError) return guard.Errors;

        var query = context.AttendanceDevices.AsNoTracking().Where(d => !d.IsDeleted);
        if (branchId.HasValue) query = query.Where(d => d.BranchId == branchId);

        var devices = await query.OrderBy(d => d.Name).ToListAsync(cancellationToken);
        return devices.Select(DeviceKeys.ToDto).ToList();
    }
}

// ── Register ─────────────────────────────────────────────────

public sealed record RegisterAttendanceDeviceCommand(Guid BranchId, string Name) : IRequest<ErrorOr<RegisteredAttendanceDeviceDto>>;

public sealed class RegisterAttendanceDeviceCommandHandler(ApplicationDbContext context)
    : IRequestHandler<RegisterAttendanceDeviceCommand, ErrorOr<RegisteredAttendanceDeviceDto>>
{
    public async Task<ErrorOr<RegisteredAttendanceDeviceDto>> Handle(RegisterAttendanceDeviceCommand request, CancellationToken cancellationToken)
    {
        var name = request.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > 200)
            return Error.Validation("Device.NameRequired", "Device name is required (up to 200 characters).");

        var guard = BranchGuard.EnsureOwnBranch(request.BranchId);
        if (guard.IsError) return guard.Errors;

        var branch = await context.Branches.AsNoTracking()
            .FirstOrDefaultAsync(b => b.Id == request.BranchId && !b.IsDeleted, cancellationToken);
        if (branch is null)
            return Error.NotFound("Branch.NotFound", "Branch not found.");

        var key = DeviceKeys.NewKey();
        var device = new AttendanceDevice
        {
            Name = name,
            ApiKeyHash = DeviceKeys.Hash(key),
            KeyPrefix = key[..Math.Min(10, key.Length)],
            BranchId = branch.Id,
            TenantId = branch.TenantId,
            IsActive = true
        };
        device.MarkAsCreated(CurrentUser.Id ?? Guid.Empty);
        context.AttendanceDevices.Add(device);
        await context.SaveChangesAsync(cancellationToken);

        return new RegisteredAttendanceDeviceDto(DeviceKeys.ToDto(device), key);
    }
}

// ── Deactivate ───────────────────────────────────────────────

public sealed record DeactivateAttendanceDeviceCommand(Guid Id) : IRequest<ErrorOr<Success>>;

public sealed class DeactivateAttendanceDeviceCommandHandler(ApplicationDbContext context)
    : IRequestHandler<DeactivateAttendanceDeviceCommand, ErrorOr<Success>>
{
    public async Task<ErrorOr<Success>> Handle(DeactivateAttendanceDeviceCommand request, CancellationToken cancellationToken)
    {
        var device = await context.AttendanceDevices
            .FirstOrDefaultAsync(d => d.Id == request.Id && !d.IsDeleted, cancellationToken);
        if (device is null || !BranchGuard.InScope(device.BranchId))
            return Error.NotFound("Device.NotFound", "Device not found.");

        device.IsActive = false;
        device.MarkAsModified(CurrentUser.Id ?? Guid.Empty);
        await context.SaveChangesAsync(cancellationToken);
        return Result.Success;
    }
}

// ── Punch from a device ──────────────────────────────────────

/// <summary>
/// SEC-10: a punch from a registered terminal. The device key is the credential (no user token);
/// the employee must belong to the device's branch. <see cref="EventTime"/> is the time the device
/// recorded (devices buffer punches while offline): with Z or an offset it is an instant, without
/// one it is the branch's wall-clock time. Missing = now.
/// </summary>
public sealed record DevicePunchCommand(
    string? ApiKey,
    string EmployeeCode,
    AttendancePunchType PunchType,
    DateTime? EventTime) : IRequest<ErrorOr<DevicePunchResult>>;

public sealed class DevicePunchCommandHandler(
    ApplicationDbContext context,
    IClock clock,
    AttendancePunchRecorder recorder,
    HrSystem.Application.Features.Organizations.Common.IOrganizationEntitlements entitlements)
    : IRequestHandler<DevicePunchCommand, ErrorOr<DevicePunchResult>>
{
    /// <summary>How far back a buffered punch may be.</summary>
    public static readonly TimeSpan MaxBacklog = TimeSpan.FromDays(7);

    public async Task<ErrorOr<DevicePunchResult>> Handle(DevicePunchCommand request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.ApiKey))
            return Error.Unauthorized("Device.KeyRequired", "A device key is required.");

        var hash = DeviceKeys.Hash(request.ApiKey);
        var device = await context.AttendanceDevices
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(d => d.ApiKeyHash == hash && !d.IsDeleted, cancellationToken);
        if (device is null || !device.IsActive || device.BranchId is null)
            return Error.Unauthorized("Device.InvalidKey", "The device key is not valid.");

        // ORG-05 / ORG-06: a device has no user token, so the subscription middleware never sees it. The device's
        // organization must still be active and paid up, and its plan must include biometric integration.
        var entitlement = await entitlements.GetAsync(device.TenantId, cancellationToken);
        if (entitlement is null)
            return Error.Unauthorized("Device.InvalidKey", "The device key is not valid.");
        if (entitlement.AccessError is { } accessError)
            return accessError;
        if (!entitlement.Allows(HrSystem.Application.Features.Organizations.Common.PlanModule.Biometric))
            return HrSystem.Application.Features.Organizations.Common.EntitlementErrors.ModuleNotInPlan(
                HrSystem.Application.Features.Organizations.Common.PlanModule.Biometric);

        if (!Enum.IsDefined(request.PunchType))
            return Error.Validation("Attendance.InvalidPunchType", "Punch type must be 1 (check-in) or 2 (check-out).");

        var code = request.EmployeeCode?.Trim();
        if (string.IsNullOrEmpty(code))
            return Error.Validation("Employee.CodeRequired", "Employee code is required.");

        var employee = await context.Employees
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.TenantId == device.TenantId && e.EmployeeCode == code && !e.IsDeleted, cancellationToken);
        if (employee is null || employee.BranchId != device.BranchId)
            return Error.NotFound("Employee.NotFound", "No employee with this code in the device's branch.");

        var setting = await context.BranchAttendanceSettings
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.BranchId == device.BranchId && !s.IsDeleted, cancellationToken);
        if (setting is { AllowFingerprint: false })
            return Error.Validation("Attendance.MethodNotAllowed", "Fingerprint attendance is not enabled for this branch.");

        var zone = await BranchTime.ForBranchAsync(context, device.BranchId, cancellationToken);
        var nowUtc = clock.UtcNow;
        var localNow = BranchTime.ToLocal(nowUtc, zone);
        var local = request.EventTime.HasValue ? BranchTime.FromClient(request.EventTime.Value, zone) : localNow;

        if (local > localNow.AddMinutes(5))
            return Error.Validation("Attendance.FutureDateNotAllowed", "Attendance time cannot be in the future.");
        if (local < localNow - MaxBacklog)
            return Error.Validation("Attendance.TooOld", "Punches older than 7 days must be imported by HR.");
        // BUG-11: from the joining date to the last working day.
        if (EmploymentPeriod.Refusal(employee.HiringDate, employee.TerminationDate, local.Date) is { } outside)
            return outside;

        var recorded = await recorder.RecordAsync(new PunchInput(
            employee.Id, employee.TenantId, device.BranchId.Value, request.PunchType,
            request.EventTime.HasValue ? BranchTime.ToUtc(local, zone) : nowUtc, local,
            AttendanceMethod.Fingerprint, Guid.Empty, setting,
            DeviceId: device.Name, AttendanceDeviceId: device.Id), cancellationToken);
        if (recorded.IsError)
            return recorded.Errors;

        device.LastUsedAt = nowUtc;
        await context.SaveChangesAsync(cancellationToken);

        return new DevicePunchResult(recorded.Value.Id, code, request.PunchType, local);
    }
}
