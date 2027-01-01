using System.ComponentModel.DataAnnotations;
using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Features.Email;
using Breakpoint.Api.Features.Registration;
using Breakpoint.Api.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Breakpoint.Api.Features.PasswordReset;

/// <summary>
/// A forgotten password (ADR-064): a link, sent by email where that is configured or handed over by an administrator,
/// lets its holder choose a new one.
/// </summary>
[ApiController]
[Route("api/auth/password-reset")]
[AllowAnonymous]
public sealed partial class PasswordResetController(
    EmailOptions emailOptions,
    UserManager<AppUser> users,
    AppDbContext db,
    PasswordResetLinks links,
    IEmailSender email,
    MailLimiter mailLimiter,
    TimeProvider clock,
    ILogger<PasswordResetController> logger) : ControllerBase
{
    /// <summary>Whether people can ask for the link themselves; otherwise an administrator makes it.</summary>
    [HttpGet]
    [ProducesResponseType<PasswordResetStatus>(StatusCodes.Status200OK)]
    public PasswordResetStatus Get() => new(emailOptions.IsConfigured);

    /// <summary>
    /// Sends the link if the address has an account. The answer never says whether it has: neither by its content nor by
    /// its timing, which is why the message goes out after it, and limits and failures are only logged.
    /// </summary>
    [HttpPost]
    [EnableRateLimiting(RegistrationServiceCollectionExtensions.RateLimitPolicy)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Start(PasswordResetRequest request)
    {
        if (!emailOptions.IsConfigured)
        {
            return NotFound();
        }

        var user = await users.FindByEmailAsync(request.Email.Trim());
        if (user is not { Email: { } address, IsDisabled: false })
        {
            return Accepted();
        }

        // A key of its own: somebody who just tried to register, and was told that they have an account, comes here next.
        var key = $"password-reset {address}";
        switch (mailLimiter.TryTake(key))
        {
            case MailLimiter.Decision.TooSoon:
                return Accepted();
            case MailLimiter.Decision.DailyLimit:
                LogDailyLimit(emailOptions.MaxPerDay);
                return Accepted();
        }

        var (token, _) = links.Create(user, PasswordResetLinks.EmailLifetime);
        // After the #: the browser never sends that part, so the token stays out of server logs and Referer headers.
        var body = $"Someone, hopefully you, asked for a new password for your Breakpoint account.\n\nChoose it here:\n{emailOptions.SiteUrl}/reset-password#{token}\n\nThe link works once, for one hour. If it wasn't you, ignore this message: your password has not changed.\n";
        _ = Task.Run(() => SendAsync(address, key, body), CancellationToken.None);
        return Accepted();
    }

    /// <summary>Sets the new password, which ends the account's sessions (within a minute). It does not sign in.</summary>
    [HttpPost("complete")]
    [EnableRateLimiting(AuthExtensions.LoginRateLimitPolicy)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Complete(CompletePasswordResetRequest request)
    {
        if (links.Read(request.Token) is not { } link
            || await users.FindByIdAsync(link.UserId.ToString()) is not { IsDisabled: false } user
            || user.SecurityStamp != link.SecurityStamp)
        {
            return InvalidLink();
        }

        // Whoever locked the account by guessing must not keep its owner out. All of it is saved with the new password, or not at all.
        user.LockoutEnd = null;
        user.AccessFailedCount = 0;
        AuditLog.Add(db, clock.GetUtcNow(), user.Id, "user.password-reset", nameof(AppUser), user.Id, new { });
        var result = await users.ResetPasswordAsync(user, await users.GeneratePasswordResetTokenAsync(user), request.Password);
        if (result.Succeeded)
        {
            LogReset(user.Id);
            return NoContent();
        }

        if (result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.ConcurrencyFailure)))
        {
            // The same link twice at once, or an administrator disabled the account meanwhile.
            return InvalidLink();
        }

        foreach (var error in result.Errors)
        {
            ModelState.AddModelError("password", error.Description);
        }

        return ValidationProblem(ModelState);
    }

    /// <summary>Runs after the request, so it may only use singletons.</summary>
    private async Task SendAsync(string address, string limiterKey, string body)
    {
        try
        {
            await email.SendAsync(address, "Choose a new Breakpoint password", body, CancellationToken.None);
        }
        catch (EmailException ex)
        {
            mailLimiter.GiveBack(limiterKey);
            LogNotSent(ex.Message);
        }
    }

    private ObjectResult InvalidLink() =>
        Problem(statusCode: StatusCodes.Status400BadRequest, title: "This link is not valid any more. Ask for a new one.");

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} chose a new password with a reset link")]
    private partial void LogReset(Guid userId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Password reset email not sent: {Reason}")]
    private partial void LogNotSent(string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Password reset email not sent: {Limit} messages in 24 hours reached")]
    private partial void LogDailyLimit(int limit);
}

public sealed record PasswordResetStatus(bool ByEmail);

public sealed record PasswordResetRequest([Required, EmailAddress, MaxLength(256)] string Email);

public sealed record CompletePasswordResetRequest(
    [Required, MaxLength(2000)] string Token,
    [Required, MaxLength(256)] string Password);
