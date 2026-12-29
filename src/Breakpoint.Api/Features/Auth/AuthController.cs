using System.ComponentModel.DataAnnotations;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Breakpoint.Api.Features.Auth;

[ApiController]
[Route("api/auth")]
public sealed class AuthController(SignInManager<AppUser> signIn, UserManager<AppUser> users) : ControllerBase
{
    /// <summary>
    /// Sets the <c>XSRF-TOKEN</c> cookie. The SPA calls this once before its first unsafe request
    /// (the login form), then copies the cookie into the <c>X-XSRF-TOKEN</c> header.
    /// </summary>
    [HttpGet("antiforgery")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public NoContentResult Antiforgery()
    {
        HttpContext.IssueAntiforgeryToken();
        return NoContent();
    }

    /// <summary>Email + password login (FR-01 AC1). Rate-limited per IP; 5 failures lock the account for 10 min.</summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(AuthExtensions.LoginRateLimitPolicy)]
    [ProducesResponseType<MeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<MeResponse>> Login(LoginRequest request)
    {
        var user = await users.FindByEmailAsync(request.Email);
        if (user is null)
        {
            // Same answer as a wrong password, and the same work: hashing takes ~100 ms, so skipping it
            // would let response timing reveal which emails have accounts.
            users.PasswordHasher.HashPassword(new AppUser { DisplayName = string.Empty }, request.Password);
            return InvalidCredentials();
        }

        var result = await signIn.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);
        if (result.IsLockedOut)
        {
            return Problem(
                statusCode: StatusCodes.Status401Unauthorized,
                title: user.IsDisabled
                    ? "This account was disabled by an administrator."
                    : "Too many failed attempts. The account is locked for 10 minutes.");
        }

        if (!result.Succeeded)
        {
            return InvalidCredentials();
        }

        // Session cookie (isPersistent: false): closing the browser ends the session.
        await signIn.SignInAsync(user, isPersistent: false);

        // The old antiforgery token belongs to the anonymous identity; issue one for the new user.
        HttpContext.User = await signIn.CreateUserPrincipalAsync(user);
        HttpContext.IssueAntiforgeryToken();

        return await ToMeResponse(user);
    }

    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<NoContentResult> Logout()
    {
        await signIn.SignOutAsync();
        HttpContext.User = new();
        HttpContext.IssueAntiforgeryToken();
        return NoContent();
    }

    /// <summary>The current user. Anonymous callers get 401 from the fallback policy (FR-01 AC5).</summary>
    [HttpGet("me")]
    [ProducesResponseType<MeResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<MeResponse>> Me()
    {
        // Loaded from the DB rather than trusted from claims: a deleted user must not keep a working session.
        var user = await users.GetUserAsync(User);
        return user is null ? Unauthorized() : await ToMeResponse(user);
    }

    private async Task<MeResponse> ToMeResponse(AppUser user) =>
        new(user.Id, user.Email ?? string.Empty, user.DisplayName, [.. await users.GetRolesAsync(user)]);

    private ObjectResult InvalidCredentials() =>
        Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid email or password.");
}

public sealed record LoginRequest(
    [Required, EmailAddress, MaxLength(256)] string Email,
    [Required, MaxLength(256)] string Password);
