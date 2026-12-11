using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Microsoft.AspNetCore.Identity;

namespace Breakpoint.Api.Infrastructure;

/// <summary>
/// Creates the first Admin (any environment, from <c>Bootstrap:*</c> settings) and the dev accounts
/// (Development only, FR-01 AC4). Registration is closed (ADR-027), so without this nobody could log in.
/// Passwords come from configuration (user-secrets / Key Vault), never from the repository.
/// </summary>
internal static partial class IdentitySeeder
{
    public static async Task SeedIdentityAsync(this WebApplication app)
    {
        var bootstrapEmail = app.Configuration["Bootstrap:AdminEmail"];
        var bootstrapPassword = app.Configuration["Bootstrap:AdminPassword"];
        var devPassword = app.Environment.IsDevelopment() ? app.Configuration["DevSeed:Password"] : null;

        if (string.IsNullOrWhiteSpace(bootstrapEmail) && string.IsNullOrWhiteSpace(devPassword))
        {
            // Nothing to seed: don't open a DB connection at startup (keeps the serverless DB paused).
            return;
        }

        await using var scope = app.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(IdentitySeeder));

        if (!string.IsNullOrWhiteSpace(bootstrapEmail) && !string.IsNullOrWhiteSpace(bootstrapPassword))
        {
            await EnsureUserAsync(users, logger, bootstrapEmail, "Administrator", bootstrapPassword, Roles.Admin);
        }

        if (!string.IsNullOrWhiteSpace(devPassword))
        {
            await EnsureUserAsync(users, logger, "admin@breakpoint.local", "Dev Admin", devPassword, Roles.Admin);
            await EnsureUserAsync(users, logger, "user@breakpoint.local", "Dev User", devPassword, Roles.User);
        }
    }

    private static async Task EnsureUserAsync(
        UserManager<AppUser> users, ILogger logger, string email, string displayName, string password, string role)
    {
        if (await users.FindByEmailAsync(email) is not null)
        {
            return;
        }

        var user = new AppUser { UserName = email, Email = email, EmailConfirmed = true, DisplayName = displayName };
        var result = await users.CreateAsync(user, password);
        if (result.Succeeded)
        {
            result = await users.AddToRoleAsync(user, role);
        }

        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"Seeding a {role} account failed: {string.Join("; ", result.Errors.Select(e => e.Description))}");
        }

        LogSeeded(logger, user.Id, role);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Seeded user {UserId} with role {Role}")]
    private static partial void LogSeeded(ILogger logger, Guid userId, string role);
}
