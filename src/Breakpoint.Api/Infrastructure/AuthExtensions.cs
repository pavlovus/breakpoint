using System.Threading.RateLimiting;
using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Breakpoint.Api.Infrastructure;

internal static class AuthExtensions
{
    /// <summary>Header the SPA copies the <see cref="AntiforgeryCookieName"/> value into on unsafe requests.</summary>
    public const string AntiforgeryHeaderName = "X-XSRF-TOKEN";

    /// <summary>Readable by JavaScript on purpose (double-submit pattern); it is not the auth cookie.</summary>
    public const string AntiforgeryCookieName = "XSRF-TOKEN";

    public const string LoginRateLimitPolicy = "login";

    /// <summary>
    /// ASP.NET Core Identity with its cookie as the only UI scheme (ADR-003): password hashing, lockout and
    /// security-stamp revalidation come from the framework instead of hand-written code.
    /// </summary>
    public static IServiceCollection AddPlatformAuth(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        // The Vite dev server talks http to the API, and antiforgery refuses to work over http with "Always".
        var secure = environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;

        services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        services.AddIdentityCore<AppUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = 12;
                // FR-01 AC1: 5 failed attempts → locked for 10 minutes.
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(10);
                options.Lockout.AllowedForNewUsers = true;
            })
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<AppDbContext>()
            .AddSignInManager()
            .AddDefaultTokenProviders();

        // A disabled account loses its sessions within a minute instead of the default 30.
        services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.FromMinutes(1));

        services.ConfigureApplicationCookie(options =>
        {
            options.Cookie.Name = "bp_auth";
            options.Cookie.HttpOnly = true;
            options.Cookie.SecurePolicy = secure;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.ExpireTimeSpan = TimeSpan.FromHours(8);
            options.SlidingExpiration = true;
            // An API must answer 401/403, not redirect to a login page; the SPA handles navigation.
            options.Events.OnRedirectToLogin = context =>
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            };
            options.Events.OnRedirectToAccessDenied = context =>
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            };
        });

        // Secure by default: every endpoint requires an authenticated user unless marked [AllowAnonymous] (§17).
        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

        // The SPA is same-origin and the auth cookie is SameSite=Strict; antiforgery is the second layer
        // (FR-01 AC3) for browsers or proxies that don't honour SameSite.
        services.AddAntiforgery(options =>
        {
            options.HeaderName = AntiforgeryHeaderName;
            options.Cookie.Name = "bp_af";
            options.Cookie.SecurePolicy = secure;
            options.Cookie.SameSite = SameSiteMode.Strict;
        });

        var loginPermitsPerMinute = configuration.GetValue("RateLimiting:LoginPermitsPerMinute", 10);
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            // Per client IP, so one attacker can't lock out everyone else's login attempts.
            options.AddPolicy(LoginRateLimitPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = loginPermitsPerMinute,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));
            options.OnRejected = async (context, cancellationToken) =>
            {
                var problems = context.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>();
                await problems.WriteAsync(new ProblemDetailsContext
                {
                    HttpContext = context.HttpContext,
                    ProblemDetails = new ProblemDetails
                    {
                        Status = StatusCodes.Status429TooManyRequests,
                        Title = "Too many requests. Try again later.",
                    },
                });
            };
        });

        // App Service terminates TLS in its front end and appends the client address to X-Forwarded-For.
        // ForwardLimit = 1 takes only the right-most entry (the one the front end added), so a client
        // can't pick its own rate-limit partition by sending a forged header.
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 1;
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
        });

        return services;
    }

    /// <summary>Signs the user in for this browser session (closing the browser ends it).</summary>
    public static async Task StartSessionAsync(this HttpContext context, SignInManager<AppUser> signIn, AppUser user)
    {
        await signIn.SignInAsync(user, isPersistent: false);
        // The old antiforgery token belongs to the anonymous identity; issue one for the new user.
        context.User = await signIn.CreateUserPrincipalAsync(user);
        context.IssueAntiforgeryToken();
    }

    /// <summary>
    /// Issues a request token bound to the current <see cref="HttpContext.User"/>. Called at app start,
    /// after login and after logout, because a token is only valid for the identity it was issued to.
    /// </summary>
    public static void IssueAntiforgeryToken(this HttpContext context)
    {
        var antiforgery = context.RequestServices.GetRequiredService<IAntiforgery>();
        var tokens = antiforgery.GetAndStoreTokens(context);
        var cookie = context.RequestServices.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.Cookie;
        context.Response.Cookies.Append(AntiforgeryCookieName, tokens.RequestToken!, new CookieOptions
        {
            HttpOnly = false,
            Secure = cookie.Build(context).Secure,
            SameSite = SameSiteMode.Strict,
            Path = "/",
        });
    }
}
