using System.Globalization;
using ErrorOr;
using HrSystem.Application.Common.PaginatedList;
using HrSystem.Domain.Entities.Notifications;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Notifications;

/// <summary>P12: one notification as its recipient sees it. Title and body follow the request language.</summary>
public sealed record NotificationDto(
    Guid Id,
    string Type,
    string Title,
    string Body,
    string TitleEn,
    string TitleAr,
    string BodyEn,
    string BodyAr,
    string? EntityType,
    Guid? EntityId,
    DateTimeOffset CreatedDate,
    bool IsRead);

public sealed record UnreadCountDto(int Count);

internal static class NotificationErrors
{
    public static readonly Error NotFound = Error.NotFound("Notification.NotFound", "Notification not found.");
    public static readonly Error NoUser = Error.Unauthorized("Notification.NoUser", "Sign in to read notifications.");
    public static readonly Error InvalidToken = Error.Validation("Device.InvalidToken", "The device token is missing or too long.");
    public static readonly Error InvalidPlatform = Error.Validation("Device.InvalidPlatform", "Platform must be android, ios or web.");
}

internal static class NotificationQueryExtensions
{
    /// <summary>The caller's own notifications. Never another user's, whatever their role.</summary>
    public static IQueryable<Notification> Mine(this ApplicationDbContext context, Guid userId)
        => context.Notifications.Where(n => n.UserId == userId);
}

public record GetMyNotificationsQuery(bool UnreadOnly = false, int PageNumber = 1, int PageSize = 20)
    : IRequest<ErrorOr<GenericResponse<PagedResult<NotificationDto>>>>;

public sealed class GetMyNotificationsQueryHandler(ApplicationDbContext context)
    : IRequestHandler<GetMyNotificationsQuery, ErrorOr<GenericResponse<PagedResult<NotificationDto>>>>
{
    public async Task<ErrorOr<GenericResponse<PagedResult<NotificationDto>>>> Handle(GetMyNotificationsQuery request, CancellationToken cancellationToken)
    {
        if (CurrentUser.Id is not { } userId)
            return NotificationErrors.NoUser;

        var pageNumber = Math.Max(1, request.PageNumber);
        var pageSize = Math.Clamp(request.PageSize, 1, PagedResultExtensions.MaxPageSize);
        var query = context.Mine(userId).AsNoTracking();
        if (request.UnreadOnly)
            query = query.Where(n => n.ReadAt == null);

        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderByDescending(n => n.CreatedDate)
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var arabic = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
        var items = rows.Select(n => new NotificationDto(
            n.Id, n.Type,
            arabic ? n.TitleAr : n.TitleEn,
            arabic ? n.BodyAr : n.BodyEn,
            n.TitleEn, n.TitleAr, n.BodyEn, n.BodyAr,
            n.EntityType, n.EntityId, n.CreatedDate, n.ReadAt.HasValue)).ToList();

        return GenericResponse<PagedResult<NotificationDto>>.SuccessResult(
            PagedResult<NotificationDto>.Create(items, total, pageNumber, pageSize));
    }
}

public record GetUnreadNotificationCountQuery : IRequest<ErrorOr<GenericResponse<UnreadCountDto>>>;

public sealed class GetUnreadNotificationCountQueryHandler(ApplicationDbContext context)
    : IRequestHandler<GetUnreadNotificationCountQuery, ErrorOr<GenericResponse<UnreadCountDto>>>
{
    public async Task<ErrorOr<GenericResponse<UnreadCountDto>>> Handle(GetUnreadNotificationCountQuery request, CancellationToken cancellationToken)
    {
        if (CurrentUser.Id is not { } userId)
            return NotificationErrors.NoUser;

        var count = await context.Mine(userId).CountAsync(n => n.ReadAt == null, cancellationToken);
        return GenericResponse<UnreadCountDto>.SuccessResult(new UnreadCountDto(count));
    }
}

public record MarkNotificationReadCommand(Guid Id) : IRequest<ErrorOr<GenericResponse>>;

public sealed class MarkNotificationReadCommandHandler(ApplicationDbContext context)
    : IRequestHandler<MarkNotificationReadCommand, ErrorOr<GenericResponse>>
{
    public async Task<ErrorOr<GenericResponse>> Handle(MarkNotificationReadCommand request, CancellationToken cancellationToken)
    {
        if (CurrentUser.Id is not { } userId)
            return NotificationErrors.NoUser;

        var notification = await context.Mine(userId).FirstOrDefaultAsync(n => n.Id == request.Id, cancellationToken);
        if (notification is null)
            return NotificationErrors.NotFound;

        if (notification.ReadAt is null)
        {
            notification.ReadAt = DateTimeOffset.UtcNow;
            await context.SaveChangesAsync(cancellationToken);
        }
        return GenericResponse.SuccessResult();
    }
}

public record MarkAllNotificationsReadCommand : IRequest<ErrorOr<GenericResponse<UnreadCountDto>>>;

public sealed class MarkAllNotificationsReadCommandHandler(ApplicationDbContext context)
    : IRequestHandler<MarkAllNotificationsReadCommand, ErrorOr<GenericResponse<UnreadCountDto>>>
{
    public async Task<ErrorOr<GenericResponse<UnreadCountDto>>> Handle(MarkAllNotificationsReadCommand request, CancellationToken cancellationToken)
    {
        if (CurrentUser.Id is not { } userId)
            return NotificationErrors.NoUser;

        var now = DateTimeOffset.UtcNow;
        var changed = await context.Mine(userId).Where(n => n.ReadAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, now), cancellationToken);
        return GenericResponse<UnreadCountDto>.SuccessResult(new UnreadCountDto(changed));
    }
}

/// <summary>
/// P12 / M6: registers the caller's device for push after login. A token already registered to another user
/// moves to the caller (the same phone signed in with another account).
/// </summary>
public record RegisterDeviceCommand(string Token, string Platform, string? Language) : IRequest<ErrorOr<GenericResponse>>;

public sealed class RegisterDeviceCommandHandler(ApplicationDbContext context)
    : IRequestHandler<RegisterDeviceCommand, ErrorOr<GenericResponse>>
{
    private static readonly string[] Platforms = ["android", "ios", "web"];

    public async Task<ErrorOr<GenericResponse>> Handle(RegisterDeviceCommand request, CancellationToken cancellationToken)
    {
        if (CurrentUser.Id is not { } userId)
            return NotificationErrors.NoUser;

        var token = request.Token?.Trim() ?? string.Empty;
        if (token.Length is 0 or > 512)
            return NotificationErrors.InvalidToken;
        var platform = request.Platform?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!Platforms.Contains(platform))
            return NotificationErrors.InvalidPlatform;
        var language = string.Equals(request.Language?.Trim(), "en", StringComparison.OrdinalIgnoreCase) ? "en" : "ar";

        var device = await context.UserDevices.IgnoreQueryFilters()
            .FirstOrDefaultAsync(d => d.Token == token, cancellationToken);
        if (device is null)
        {
            device = new UserDevice { Token = token };
            context.UserDevices.Add(device);
        }

        device.UserId = userId;
        device.Platform = platform;
        device.Language = language;
        device.LastSeenAt = DateTimeOffset.UtcNow;
        device.IsDeleted = false;
        await context.SaveChangesAsync(cancellationToken);
        return GenericResponse.SuccessResult();
    }
}

/// <summary>Removes the caller's device at logout, or when push is turned off in the app settings.</summary>
public record RemoveDeviceCommand(string Token) : IRequest<ErrorOr<GenericResponse>>;

public sealed class RemoveDeviceCommandHandler(ApplicationDbContext context)
    : IRequestHandler<RemoveDeviceCommand, ErrorOr<GenericResponse>>
{
    public async Task<ErrorOr<GenericResponse>> Handle(RemoveDeviceCommand request, CancellationToken cancellationToken)
    {
        if (CurrentUser.Id is not { } userId)
            return NotificationErrors.NoUser;

        var token = request.Token?.Trim() ?? string.Empty;
        // Only the caller's own device: a token of someone else is left alone (no error, nothing to reveal).
        var device = await context.UserDevices.IgnoreQueryFilters()
            .FirstOrDefaultAsync(d => d.Token == token && d.UserId == userId, cancellationToken);
        if (device is not null)
        {
            context.UserDevices.Remove(device);
            await context.SaveChangesAsync(cancellationToken);
        }
        return GenericResponse.SuccessResult();
    }
}
