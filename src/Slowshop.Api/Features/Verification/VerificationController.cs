using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Slowshop.Api.Infrastructure;

namespace Slowshop.Api.Features.Verification;

/// <summary>Serves the ownership-verification file Breakpoint fetches before every run (FR-03 AC3, FR-13).</summary>
[ApiController]
public sealed class VerificationController(IOptions<VerificationOptions> options) : ControllerBase
{
    [HttpGet("/.well-known/breakpoint-verification.txt")]
    [Produces("text/plain")]
    public IActionResult Get() =>
        string.IsNullOrWhiteSpace(options.Value.Token)
            ? NotFound()
            : Content(options.Value.Token, "text/plain");
}
