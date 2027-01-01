using HrSystem.API.Controllers.Shared;
using HrSystem.API.Settings;
using HrSystem.Shared.Common;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace HrSystem.API.Controllers;

/// <summary>MOB-GAP-29: what the mobile app asks before sign-in.</summary>
[Route("api/[controller]")]
[AllowAnonymous]
public class AppController : APIBaseController
{
    private readonly IOptionsSnapshot<MobileAppOptions> _options;

    public AppController(IOptionsSnapshot<MobileAppOptions> options) => _options = options;

    /// <summary>
    /// The minimum and latest app build for a platform (android or ios), and the store link.
    /// Needs no token: an app too old to sign in must still learn that it has to update.
    /// </summary>
    [HttpGet("version")]
    public IActionResult GetVersion([FromQuery] string? platform)
    {
        var p = platform?.Trim().ToLowerInvariant();
        if (p is not ("android" or "ios"))
            return BadRequest(GenericResponse<object>.FailureResult("platform must be android or ios"));

        var v = p == "ios" ? _options.Value.Ios : _options.Value.Android;
        var min = Math.Max(0, v.MinBuild);
        var latest = Math.Max(min, v.LatestBuild);
        return Ok(GenericResponse<AppVersionDto>.SuccessResult(new AppVersionDto(min, latest, v.StoreUrl)));
    }
}

public sealed record AppVersionDto(int MinBuild, int LatestBuild, string? StoreUrl);
