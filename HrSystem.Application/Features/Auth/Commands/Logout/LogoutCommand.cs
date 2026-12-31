using ErrorOr;
using HrSystem.Infrustructure.Identity;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.AspNetCore.Http;

namespace HrSystem.Application.Features.Auth.Commands.Logout;

/// <summary>Revokes the refresh token of this device. Always succeeds, so it reveals nothing about the token.</summary>
public record LogoutCommand(string? RefreshToken) : IRequest<ErrorOr<GenericResponse>>;

public class LogoutCommandHandler : IRequestHandler<LogoutCommand, ErrorOr<GenericResponse>>
{
    private readonly IRefreshTokenService _refreshTokens;
    private readonly IHttpContextAccessor _http;

    public LogoutCommandHandler(IRefreshTokenService refreshTokens, IHttpContextAccessor http)
    {
        _refreshTokens = refreshTokens;
        _http = http;
    }

    public async Task<ErrorOr<GenericResponse>> Handle(LogoutCommand request, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            var (_, token) = await _refreshTokens.GetActiveAsync(request.RefreshToken, cancellationToken);
            if (token is not null)
            {
                var ip = _http.HttpContext?.Connection.RemoteIpAddress?.ToString();
                await _refreshTokens.RevokeAsync(token, "Logout", ip, cancellationToken);
            }
        }

        return new GenericResponse { Success = true, Message = "Signed out" };
    }
}
