using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;

namespace Breakpoint.Api.Features.Auth;

[ApiController]
[Route("api/auth")]
public sealed class AuthController : ControllerBase
{
    /// <summary>The current user. Anonymous callers get 401 from the fallback policy (FR-01 AC5).</summary>
    [HttpGet("me")]
    [ProducesResponseType<MeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<MeResponse> Me() => new MeResponse(
        Id: User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty,
        Email: User.FindFirstValue(ClaimTypes.Email) ?? string.Empty,
        DisplayName: User.FindFirstValue(ClaimTypes.Name) ?? string.Empty,
        Roles: [.. User.FindAll(ClaimTypes.Role).Select(c => c.Value)]);
}
