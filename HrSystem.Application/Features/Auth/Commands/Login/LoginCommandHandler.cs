using ErrorOr;
using HrSystem.Application.Features.Auth.Common;
using HrSystem.Application.Features.EmployeeRequests.Dtos;
using HrSystem.Domain.Entities.Account;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Linq;
using HrSystem.Application.Features.EmployeeRequests.Common;

namespace HrSystem.Application.Features.Auth.Commands.Login;

public class LoginCommandHandler : IRequestHandler<LoginCommand, ErrorOr<GenericResponse<LoginResponse>>>
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ApplicationDbContext _context;
    private readonly IAuthSessionService _sessions;
    private readonly HrSystem.Application.Features.Organizations.Common.IOrganizationEntitlements _entitlements;

    public LoginCommandHandler(
        UserManager<ApplicationUser> userManager,
        ApplicationDbContext context,
        IAuthSessionService sessions,
        HrSystem.Application.Features.Organizations.Common.IOrganizationEntitlements entitlements)
    {
        _userManager = userManager;
        _context = context;
        _sessions = sessions;
        _entitlements = entitlements;
    }

    public async Task<ErrorOr<GenericResponse<LoginResponse>>> Handle(
        LoginCommand request,
        CancellationToken cancellationToken)
    {
        // SEC-16: an unknown user, a wrong password and a disabled account with a wrong password all get the
        // same answer. Only the right password learns why the account cannot sign in.
        var user = await _userManager.FindByNameAsync(request.Username);
        if (user == null)
            return AuthErrors.InvalidCredentials;

        // SEC-27: Identity lockout. Wrong passwords are counted; after MaxFailedAccessAttempts the account is
        // locked for a while, even for the right password.
        var lockedOut = await _userManager.IsLockedOutAsync(user);

        var isPasswordValid = await _userManager.CheckPasswordAsync(user, request.Password);
        if (!isPasswordValid)
        {
            if (!lockedOut)
                await _userManager.AccessFailedAsync(user);
            return AuthErrors.InvalidCredentials;
        }

        // SEC-16 / SEC-25: inactive user, ended employment, inactive or unpaid organization.
        var account = await _sessions.CheckAccountAsync(user, cancellationToken);
        if (account.IsError)
            return account.Errors;

        if (lockedOut)
            return AuthErrors.LockedOut;

        // Two logins of the same user at once (web and mobile) must not collide on the Identity concurrency stamp:
        // a failed UserManager update leaves the tracked user dirty and the refresh-token save then throws (500).
        // The failed-attempt reset and the last login are written straight to the row instead.
        var loginTime = DateTimeOffset.UtcNow;
        await _context.Users
            .Where(u => u.Id == user.Id)
            .ExecuteUpdateAsync(set => set
                .SetProperty(u => u.AccessFailedCount, 0)
                .SetProperty(u => u.LastLogin, loginTime), cancellationToken);

        var session = await _sessions.IssueAsync(user, cancellationToken);
        var roles = session.Claims.Roles;
        var branchId = session.Claims.BranchId;
        var employeeId = session.Claims.EmployeeId;

        // D-02: the request types the organization enabled, with its own sub-types.
        var branchRequestAccess = branchId.HasValue
            ? await BranchRequestAvailabilityBuilder.BuildAsync(_context, branchId.Value, includeHidden: false, cancellationToken)
            : new List<BranchRequestAvailabilityDto>();

        // ── Load organization settings ────────────────────────
        OrganizationSettingDto? organizationSetting = null;
        var isSuperAdmin = roles.Contains(RoleNames.SuperAdmin, StringComparer.OrdinalIgnoreCase);

        if (!isSuperAdmin && user.OrganizationId != Guid.Empty)
        {
            var org = await _context.Organizations
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(o => o.Id == user.OrganizationId && !o.IsDeleted, cancellationToken);

            if (org is not null)
            {
                var entitlement = await _entitlements.GetFreshAsync(org.Id, cancellationToken); // the current plan
                organizationSetting = new OrganizationSettingDto
                {
                    OrganizationId = org.Id,
                    NameAr = org.NameAr,
                    NameEn = org.NameEn,
                    Code = org.Code,
                    Industry = org.Industry,
                    LogoUrl = org.LogoUrl,
                    Email = org.Email,
                    PhoneNumber = org.PhoneNumber,
                    Website = org.Website,
                    AddressAr = org.AddressAr,
                    AddressEn = org.AddressEn,
                    City = org.City,
                    Country = org.Country,
                    TimeZone = org.TimeZone,
                    Currency = org.Currency,
                    WeekStartDay = org.WeekStartDay,
                    DefaultLanguage = LanguageDefaults.NormalizeOrDefault(org.DefaultLanguage),
                    IsActive = org.IsActive,
                    IsTrialPeriod = org.IsTrialPeriod,
                    TrialEndDate = org.TrialEndDate,
                    SubscriptionEndDate = org.SubscriptionEndDate,
                    MaxEmployees = entitlement?.MaxEmployees ?? org.MaxEmployees,
                    CurrentEmployeeCount = await _entitlements.CountSeatsAsync(org.Id, cancellationToken), // ORG-04: counted, not stored
                    AllowPayrollModule = entitlement?.Payroll ?? true,
                    AllowBiometricIntegration = entitlement?.Biometric ?? true,
                    AllowPerformanceModule = entitlement?.Performance ?? true,
                    AllowCustomReports = entitlement?.CustomReports ?? true,
                    AllowAPIAccess = entitlement?.ApiAccess ?? true
                };
            }
        }

        // ── Load branch attendance configuration ─────────────
        BranchAttendanceConfigDto? branchAttendanceConfig = null;
        if (branchId.HasValue)
        {
            var attendanceSetting = await _context.BranchAttendanceSettings
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Include(s => s.CheckInPoints.Where(p => !p.IsDeleted && p.IsActive))
                .FirstOrDefaultAsync(s => s.BranchId == branchId.Value && !s.IsDeleted, cancellationToken);

            if (attendanceSetting is not null)
            {
                // ── Check biometric enrollment status ────────────
                BiometricEnrollmentDto? biometricEnrollment = null;
                if (employeeId.HasValue)
                {
                    var enrolledBiometrics = await _context.EmployeeBiometrics
                        .IgnoreQueryFilters()
                        .AsNoTracking()
                        .Where(b => b.EmployeeId == employeeId.Value && b.IsActive && !b.IsDeleted)
                        .Select(b => b.BiometricType)
                        .ToListAsync(cancellationToken);

                    var hasFaceId = enrolledBiometrics.Contains(Domain.Enums.BiometricType.FaceId);
                    var hasFingerprint = enrolledBiometrics.Contains(Domain.Enums.BiometricType.Fingerprint);

                    var pendingMethods = new List<string>();
                    if (attendanceSetting.AllowFaceId && !hasFaceId)
                        pendingMethods.Add("FaceId");
                    if (attendanceSetting.AllowFingerprint && !hasFingerprint)
                        pendingMethods.Add("Fingerprint");

                    biometricEnrollment = new BiometricEnrollmentDto
                    {
                        IsFaceIdEnrolled = hasFaceId,
                        IsFingerprintEnrolled = hasFingerprint,
                        RequiresEnrollment = pendingMethods.Count > 0,
                        PendingEnrollmentMethods = pendingMethods
                    };
                }

                branchAttendanceConfig = new BranchAttendanceConfigDto
                {
                    SettingId = attendanceSetting.Id,
                    BranchId = attendanceSetting.BranchId.GetValueOrDefault(),
                    PrimaryMethod = attendanceSetting.PrimaryMethod.ToString(),
                    AllowFaceId = attendanceSetting.AllowFaceId,
                    AllowLocation = attendanceSetting.AllowLocation,
                    AllowFingerprint = attendanceSetting.AllowFingerprint,
                    AllowManual = attendanceSetting.AllowManual,
                    RequireLocationValidation = attendanceSetting.RequireLocationValidation,
                    DefaultGeofenceRadiusMeters = attendanceSetting.DefaultGeofenceRadiusMeters,
                    FaceIdConfidenceThreshold = attendanceSetting.FaceIdConfidenceThreshold,
                    FaceIdRequireLiveness = attendanceSetting.FaceIdRequireLiveness,
                    AllowMultipleCheckInsPerDay = attendanceSetting.AllowMultipleCheckInsPerDay,
                    CheckInPoints = attendanceSetting.CheckInPoints
                        .OrderBy(p => p.DisplayOrder)
                        .Select(p => new CheckInPointInfoDto
                        {
                            Id = p.Id,
                            NameAr = p.NameAr,
                            NameEn = p.NameEn,
                            Latitude = p.Latitude,
                            Longitude = p.Longitude,
                            RadiusMeters = p.RadiusMeters,
                            IsCheckInPoint = p.IsCheckInPoint,
                            IsCheckOutPoint = p.IsCheckOutPoint,
                            Address = p.Address
                        }).ToList(),
                    BiometricEnrollment = biometricEnrollment
                };
            }
        }

        var response = new LoginResponse(
            AccessToken: session.AccessToken,
            ExpiresAt: session.ExpiresAt,
            UserId: user.Id.ToString(),
            FullName: user.FullName ?? string.Empty,
            Email: user.Email ?? string.Empty,
            Roles: roles.ToList(),
            BranchId: branchId,
            EmployeeId: employeeId,
            BranchRequestAccess: branchRequestAccess,
            BranchAttendanceConfig: branchAttendanceConfig,
            OrganizationSetting: organizationSetting,
            MustChangePassword: user.MustChangePassword,
            RefreshToken: session.RefreshToken,
            RefreshTokenExpiresAt: session.RefreshTokenExpiresAt);

        return new GenericResponse<LoginResponse>
        {
            Success = true,
            Message = "Login successful",
            Data = response
        };
    }
}
