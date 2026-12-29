using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Features.Auth;
using Breakpoint.Api.Features.Runs;
using Breakpoint.Api.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.Features.Admin;

/// <summary>Accounts: created here (FR-01 AC2) or, where it is switched on, by registration (F-22); disabled only here.</summary>
[ApiController]
[Route("api/admin/users")]
[Authorize(Roles = Roles.Admin)]
public sealed partial class AdminUsersController(
    UserManager<AppUser> users, AppDbContext db, TimeProvider clock, ILogger<AdminUsersController> logger) : ControllerBase
{
    [HttpGet]
    public async Task<IReadOnlyList<AdminUserResponse>> List(CancellationToken cancellationToken)
    {
        var all = await users.Users.AsNoTracking().OrderBy(u => u.Email).Take(500).ToListAsync(cancellationToken);
        var result = new List<AdminUserResponse>(all.Count);
        foreach (var user in all)
        {
            result.Add(new(user.Id, user.Email ?? string.Empty, user.DisplayName, [.. await users.GetRolesAsync(user)], user.IsDisabled));
        }

        return result;
    }

    [HttpPost]
    [ProducesResponseType<MeResponse>(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<MeResponse>> Create(CreateUserRequest request)
    {
        var user = new AppUser
        {
            UserName = request.Email,
            Email = request.Email,
            EmailConfirmed = true,
            DisplayName = request.DisplayName,
        };

        // Saved by CreateAsync together with the user: the store shares this DbContext. A rejected user saves neither.
        // No email in the details: the audit log is append-only, and the user's id is enough to find it (§17).
        var adminId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        AuditLog.Add(db, clock.GetUtcNow(), adminId, "user.create", nameof(AppUser), user.Id, new { request.IsAdmin });
        var result = await users.CreateAsync(user, request.Password);
        if (result.Succeeded)
        {
            result = await users.AddToRoleAsync(user, request.IsAdmin ? Roles.Admin : Roles.User);
        }

        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
            {
                ModelState.AddModelError(error.Code.StartsWith("Password", StringComparison.Ordinal) ? "password" : "email", error.Description);
            }

            return ValidationProblem(ModelState);
        }

        // Ids only: emails are PII and stay out of logs (§17).
        LogUserCreated(adminId, user.Id, request.IsAdmin);
        var response = new MeResponse(user.Id, user.Email, user.DisplayName, [request.IsAdmin ? Roles.Admin : Roles.User]);
        return Created($"/api/admin/users/{user.Id}", response);
    }

    /// <summary>
    /// Ends the account's sessions (within a minute), its CI tokens and its active runs. Its data stays, and enabling it
    /// gives everything back but the stopped runs.
    /// </summary>
    [HttpPost("{id:guid}/disable")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<IActionResult> Disable(Guid id, CancellationToken cancellationToken) => SetDisabledAsync(id, disabled: true, cancellationToken);

    [HttpPost("{id:guid}/enable")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<IActionResult> Enable(Guid id, CancellationToken cancellationToken) => SetDisabledAsync(id, disabled: false, cancellationToken);

    private async Task<IActionResult> SetDisabledAsync(Guid id, bool disabled, CancellationToken cancellationToken)
    {
        var adminId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        if (id == adminId)
        {
            // Also means that there is always an administrator left.
            return Problem(statusCode: StatusCodes.Status409Conflict, title: "You can't disable your own account.");
        }

        for (var attempt = 0; ; attempt++)
        {
            var user = await db.Users.SingleOrDefaultAsync(u => u.Id == id, cancellationToken);
            if (user is null)
            {
                return NotFound();
            }

            if (user.IsDisabled == disabled)
            {
                return NoContent();
            }

            var now = clock.GetUtcNow();
            user.LockoutEnabled = true;
            user.LockoutEnd = disabled ? AppUser.DisabledUntil : null;
            user.AccessFailedCount = 0;
            // A new stamp ends the sessions; the concurrency stamp makes a login at the same moment start over.
            user.SecurityStamp = Guid.NewGuid().ToString();
            user.ConcurrencyStamp = Guid.NewGuid().ToString();
            var stopped = disabled ? await ActiveRuns.StageStopAsync(db.Runs.Where(r => r.Project.OwnerId == id), now, cancellationToken) : 0;
            AuditLog.Add(db, now, adminId, disabled ? "user.disable" : "user.enable", nameof(AppUser), id, new { stoppedRuns = stopped });
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                LogUserSwitched(adminId, id, disabled, stopped);
                return NoContent();
            }
            catch (DbUpdateConcurrencyException) when (attempt < 5)
            {
                // The user signed in or a run changed meanwhile.
                db.ChangeTracker.Clear();
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Admin {AdminId} set user {UserId} disabled: {Disabled}; {Runs} active run(s) stopped")]
    private partial void LogUserSwitched(Guid adminId, Guid userId, bool disabled, int runs);

    [LoggerMessage(Level = LogLevel.Information, Message = "Admin {AdminId} created user {UserId} (admin: {IsAdmin})")]
    private partial void LogUserCreated(Guid adminId, Guid userId, bool isAdmin);
}

public sealed record AdminUserResponse(Guid Id, string Email, string DisplayName, IReadOnlyList<string> Roles, bool IsDisabled);

public sealed record CreateUserRequest(
    [Required, EmailAddress, MaxLength(256)] string Email,
    [Required, MaxLength(100)] string DisplayName,
    [Required, MaxLength(256)] string Password,
    bool IsAdmin = false);
