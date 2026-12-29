using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Features.Auth;
using Breakpoint.Api.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.Features.Admin;

/// <summary>Registration is closed in Phase A (ADR-027): only an Admin creates accounts (FR-01 AC2).</summary>
[ApiController]
[Route("api/admin/users")]
[Authorize(Roles = Roles.Admin)]
public sealed partial class AdminUsersController(
    UserManager<AppUser> users, AppDbContext db, TimeProvider clock, ILogger<AdminUsersController> logger) : ControllerBase
{
    [HttpGet]
    public async Task<IReadOnlyList<MeResponse>> List(CancellationToken cancellationToken)
    {
        var all = await users.Users.AsNoTracking().OrderBy(u => u.Email).Take(500).ToListAsync(cancellationToken);
        var result = new List<MeResponse>(all.Count);
        foreach (var user in all)
        {
            result.Add(new(user.Id, user.Email ?? string.Empty, user.DisplayName, [.. await users.GetRolesAsync(user)]));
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

    [LoggerMessage(Level = LogLevel.Information, Message = "Admin {AdminId} created user {UserId} (admin: {IsAdmin})")]
    private partial void LogUserCreated(Guid adminId, Guid userId, bool isAdmin);
}

public sealed record CreateUserRequest(
    [Required, EmailAddress, MaxLength(256)] string Email,
    [Required, MaxLength(100)] string DisplayName,
    [Required, MaxLength(256)] string Password,
    bool IsAdmin = false);
