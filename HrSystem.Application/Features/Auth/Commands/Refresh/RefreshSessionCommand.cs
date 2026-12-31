using ErrorOr;
using HrSystem.Application.Features.Auth.Common;
using HrSystem.Infrustructure.Identity;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using HrSystem.Domain.Entities.Account;

namespace HrSystem.Application.Features.Auth.Commands.Refresh;

/// <summary>Exchanges a refresh token for a new access token and a new refresh token (the old one is revoked).</summary>
public record RefreshSessionCommand(string RefreshToken) : IRequest<ErrorOr<GenericResponse<RefreshSessionResponse>>>;

public record RefreshSessionResponse(
    string AccessToken,
    DateTime ExpiresAt,
    string RefreshToken,
    DateTime RefreshTokenExpiresAt,
    List<string> Roles,
    Guid? BranchId,
    Guid? EmployeeId);

public class RefreshSessionCommandHandler
    : IRequestHandler<RefreshSessionCommand, ErrorOr<GenericResponse<RefreshSessionResponse>>>
{
    private readonly IRefreshTokenService _refreshTokens;
    private readonly IAuthSessionService _sessions;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IHttpContextAccessor _http;

    public RefreshSessionCommandHandler(
        IRefreshTokenService refreshTokens,
        IAuthSessionService sessions,
        UserManager<ApplicationUser> userManager,
        IHttpContextAccessor http)
    {
        _refreshTokens = refreshTokens;
        _sessions = sessions;
        _userManager = userManager;
        _http = http;
    }

    public async Task<ErrorOr<GenericResponse<RefreshSessionResponse>>> Handle(
        RefreshSessionCommand request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
            return AuthErrors.InvalidRefreshToken;

        var (user, token) = await _refreshTokens.GetActiveAsync(request.RefreshToken, cancellationToken);
        if (user is null || token is null)
            return AuthErrors.InvalidRefreshToken;

        var ip = _http.HttpContext?.Connection.RemoteIpAddress?.ToString();

        // A password, role or status change rotates the security stamp: sessions issued before it end here.
        // Every refusal is 401, so the app goes back to the login screen; the login then says why.
        var stampChanged = !string.Equals(token.SecurityStamp, user.SecurityStamp, StringComparison.Ordinal);
        var account = stampChanged ? default : await _sessions.CheckAccountAsync(user, cancellationToken);
        if (stampChanged || account.IsError || user.MustChangePassword || await _userManager.IsLockedOutAsync(user))
        {
            await _refreshTokens.RevokeAsync(token, stampChanged ? "Security stamp changed" : "Account cannot sign in", ip, cancellationToken);
            return AuthErrors.InvalidRefreshToken;
        }

        var (newRefresh, newRefreshExpires) = await _refreshTokens.RotateAsync(token, user, ip, cancellationToken);
        var session = await _sessions.IssueAccessTokenAsync(user, cancellationToken);

        return new GenericResponse<RefreshSessionResponse>
        {
            Success = true,
            Message = "Session refreshed",
            Data = new RefreshSessionResponse(
                session.AccessToken,
                session.ExpiresAt,
                newRefresh,
                newRefreshExpires,
                session.Claims.Roles,
                session.Claims.BranchId,
                session.Claims.EmployeeId)
        };
    }
}
