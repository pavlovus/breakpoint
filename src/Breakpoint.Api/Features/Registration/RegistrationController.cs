using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Net.Mail;
using System.Security.Cryptography;
using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Features.Auth;
using Breakpoint.Api.Features.Email;
using Breakpoint.Api.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.Features.Registration;

/// <summary>
/// Open registration (F-22, ADR-054) in two steps: ask for a link by email, then choose name and password behind that
/// link. Nothing is stored before the second step, so nobody can prepare an account (with a password they know) for
/// somebody else's address, and unconfirmed accounts don't exist.
/// </summary>
[ApiController]
[Route("api/auth/register")]
[AllowAnonymous]
public sealed partial class RegistrationController(
    RegistrationOptions options,
    EmailOptions emailOptions,
    UserManager<AppUser> users,
    SignInManager<AppUser> signIn,
    AppDbContext db,
    IEmailSender email,
    MailLimiter mailLimiter,
    IDataProtectionProvider protection,
    TimeProvider clock,
    ILogger<RegistrationController> logger) : ControllerBase
{
    public static readonly TimeSpan LinkLifetime = TimeSpan.FromHours(24);

    private readonly IDataProtector _protector = protection.CreateProtector("Breakpoint.Registration.v1");

    /// <summary>Whether the sign-in page should offer to create an account.</summary>
    [HttpGet]
    [ProducesResponseType<RegistrationStatus>(StatusCodes.Status200OK)]
    public RegistrationStatus Get() => new(options.Enabled);

    /// <summary>
    /// Sends the link. The answer is the same whether or not the address has an account: the difference is only in the
    /// message, which only its owner reads.
    /// </summary>
    [HttpPost]
    [EnableRateLimiting(RegistrationServiceCollectionExtensions.RateLimitPolicy)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Start(RegisterRequest request, CancellationToken cancellationToken)
    {
        if (!options.Enabled)
        {
            return NotFound();
        }

        var address = request.Email.Trim();
        // The whole input must be the address ("Name <a@b.c>" is not), and one that Identity accepts as a user name.
        if (!MailAddress.TryCreate(address, out var parsed) || parsed.Address != address
            || address.Any(c => !users.Options.User.AllowedUserNameCharacters.Contains(c, StringComparison.Ordinal)))
        {
            ModelState.AddModelError("email", "Enter a valid email address.");
            return ValidationProblem(ModelState);
        }

        if (await IsFullAsync(cancellationToken))
        {
            return Full();
        }

        switch (mailLimiter.TryTake(address))
        {
            case MailLimiter.Decision.TooSoon:
                // Saying so would tell a stranger that somebody just registered with this address.
                return Accepted();
            case MailLimiter.Decision.DailyLimit:
                LogDailyLimit(emailOptions.MaxPerDay);
                return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Too many registrations today. Try again tomorrow.");
        }

        var site = emailOptions.SiteUrl;
        var (subject, body) = await users.FindByEmailAsync(address) is null
            // After the #: the browser never sends that part, so the token stays out of server logs and Referer headers.
            ? ("Create your Breakpoint account",
                $"Someone, hopefully you, asked for a Breakpoint account for this address.\n\nChoose your name and password here:\n{site}/register#{CreateToken(address)}\n\nThe link works once, for 24 hours. If it wasn't you, ignore this message: no account exists until the link is used.\n")
            : ("You already have a Breakpoint account",
                $"Someone, hopefully you, asked for a Breakpoint account for this address, but it already has one.\n\nSign in here:\n{site}/login\n\nIf it wasn't you, ignore this message: nothing has changed.\n");
        try
        {
            await email.SendAsync(address, subject, body, cancellationToken);
        }
        catch (EmailException ex)
        {
            mailLimiter.GiveBack(address);
            LogNotSent(ex.Message);
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "The email could not be sent. Try again in a few minutes.");
        }

        return Accepted();
    }

    /// <summary>Creates the account the link was sent for, and signs in.</summary>
    [HttpPost("complete")]
    [EnableRateLimiting(AuthExtensions.LoginRateLimitPolicy)]
    [ProducesResponseType<MeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<MeResponse>> Complete(CompleteRegistrationRequest request, CancellationToken cancellationToken)
    {
        if (!options.Enabled)
        {
            return NotFound();
        }

        if (ReadToken(request.Token) is not { } address)
        {
            return Problem(statusCode: StatusCodes.Status400BadRequest, title: "This link is not valid or has expired. Ask for a new one.");
        }

        if (await users.FindByEmailAsync(address) is not null)
        {
            return AlreadyUsed();
        }

        if (await IsFullAsync(cancellationToken))
        {
            return Full();
        }

        var user = new AppUser { UserName = address, Email = address, EmailConfirmed = true, DisplayName = request.DisplayName.Trim() };
        AuditLog.Add(db, clock.GetUtcNow(), user.Id, "user.register", nameof(AppUser), user.Id, new { });
        IdentityResult result;
        try
        {
            result = await users.CreateAsync(user, request.Password);
        }
        catch (DbUpdateException)
        {
            // The same link twice at once: the unique index on the user name let one of them win.
            return AlreadyUsed();
        }

        if (result.Succeeded)
        {
            result = await users.AddToRoleAsync(user, Roles.User);
        }

        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
            {
                ModelState.AddModelError(error.Code.StartsWith("Password", StringComparison.Ordinal) ? "password" : "email", error.Description);
            }

            return ValidationProblem(ModelState);
        }

        LogRegistered(user.Id);
        await HttpContext.StartSessionAsync(signIn, user);
        return new MeResponse(user.Id, address, user.DisplayName, [Roles.User]);
    }

    /// <summary>Encrypted and signed, URL-safe. Holds the address and the expiry, so nothing has to be stored.</summary>
    private string CreateToken(string address) =>
        _protector.Protect($"{(clock.GetUtcNow() + LinkLifetime).ToUnixTimeSeconds()}|{address}");

    private string? ReadToken(string token)
    {
        try
        {
            var parts = _protector.Unprotect(token).Split('|', 2);
            return long.Parse(parts[0], CultureInfo.InvariantCulture) > clock.GetUtcNow().ToUnixTimeSeconds() ? parts[1] : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private async Task<bool> IsFullAsync(CancellationToken cancellationToken) => await users.Users.CountAsync(cancellationToken) >= options.MaxUsers;

    private ObjectResult Full() =>
        Problem(statusCode: StatusCodes.Status409Conflict, title: "Registration is full at the moment. Ask an administrator for an account.");

    private ObjectResult AlreadyUsed() =>
        Problem(statusCode: StatusCodes.Status409Conflict, title: "This link was already used. Sign in with the password you chose.");

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserId} registered")]
    private partial void LogRegistered(Guid userId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Registration email not sent: {Reason}")]
    private partial void LogNotSent(string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Registration emails stopped for today: {Limit} sent in 24 hours")]
    private partial void LogDailyLimit(int limit);
}

public sealed record RegistrationStatus(bool Enabled);

public sealed record RegisterRequest([Required, EmailAddress, MaxLength(256)] string Email);

public sealed record CompleteRegistrationRequest(
    [Required, MaxLength(2000)] string Token,
    [Required, MaxLength(100)] string DisplayName,
    [Required, MaxLength(256)] string Password);
