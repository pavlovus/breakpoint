using Breakpoint.Api.Data;
using Breakpoint.Api.Features.Runs;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.Features.Reports;

/// <summary>The report of an ended run (FR-08). The run is looked up through the owner filter: someone else's is a 404.</summary>
[ApiController]
public sealed class ReportsController(AppDbContext db, RunReports reports) : ControllerBase
{
    [HttpGet("api/runs/{id:guid}/report")]
    [ProducesResponseType<RunReport>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<RunReport>> Get(Guid id, CancellationToken cancellationToken)
    {
        var run = await db.Runs.SingleOrDefaultAsync(r => r.Id == id, cancellationToken);
        if (run is null)
        {
            return NotFound();
        }

        if (!RunStateMachine.IsTerminal(run.Status))
        {
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "The run has not ended yet; the live view shows its numbers so far.");
        }

        return await reports.GetAsync(run, cancellationToken);
    }
}
