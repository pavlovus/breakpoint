using System.Text.Json;
using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Breakpoint.Api.Features.Scenarios;
using Breakpoint.Contracts.Scenarios;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Breakpoint.Api.Infrastructure;

/// <summary>
/// Creates the first Admin (any environment, from <c>Bootstrap:*</c> settings) and the dev data
/// (Development only, FR-01 AC4: two accounts, a verified local Slowshop target, a sample scenario).
/// Registration is closed (ADR-027), so without this nobody could log in.
/// Passwords come from configuration (user-secrets / Key Vault), never from the repository.
/// </summary>
internal static partial class StartupSeeder
{
    public static async Task SeedAsync(this WebApplication app)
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
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(StartupSeeder));

        if (!string.IsNullOrWhiteSpace(bootstrapEmail) && !string.IsNullOrWhiteSpace(bootstrapPassword))
        {
            await EnsureUserAsync(users, logger, bootstrapEmail, "Administrator", bootstrapPassword, Roles.Admin);
        }

        if (!string.IsNullOrWhiteSpace(devPassword))
        {
            await EnsureUserAsync(users, logger, "admin@breakpoint.local", "Dev Admin", devPassword, Roles.Admin);
            var user = await EnsureUserAsync(users, logger, "user@breakpoint.local", "Dev User", devPassword, Roles.User);
            await EnsureDemoProjectAsync(
                scope.ServiceProvider.GetRequiredService<AppDbContext>(),
                scope.ServiceProvider.GetRequiredService<TimeProvider>(),
                user.Id,
                app.Configuration["DevSeed:SlowshopOrigin"] ?? "http://localhost:5201");
        }
    }

    /// <summary>
    /// A local Slowshop target marked verified without fetching the file, so the demo flow works offline.
    /// Development only: in every other environment verification is always a real fetch.
    /// </summary>
    private static async Task EnsureDemoProjectAsync(AppDbContext db, TimeProvider clock, Guid ownerId, string slowshopOrigin)
    {
        // No HTTP request here, so no current user: the owner filter must be lifted explicitly.
        if (await db.Projects.IgnoreQueryFilters([AppDbContext.OwnerFilter]).AnyAsync(p => p.OwnerId == ownerId))
        {
            return;
        }

        var now = clock.GetUtcNow();
        var project = new Project { OwnerId = ownerId, Name = "Demo", CreatedAt = now };
        var target = new Target
        {
            ProjectId = project.Id,
            Origin = slowshopOrigin,
            VerificationToken = "bpv_dev-seed",
            VerifiedAt = now,
            VerificationExpiresAt = now.AddDays(30),
            CreatedAt = now,
        };
        var definition = new ScenarioDefinition
        {
            Steps =
            [
                new ScenarioStep { Name = "Product list", Method = "GET", Path = "/api/products?page=1" },
                new ScenarioStep { Name = "Search", Method = "GET", Path = "/api/products/search?q=Model%204", ThinkTimeMs = 250 },
            ],
            Stages = [new LoadStage(30, 20), new LoadStage(60, 20), new LoadStage(30, 60)],
            Thresholds = new ScenarioThresholds { P95LatencyMs = 500, MaxErrorRatePercent = 1 },
        };
        var scenario = new Scenario
        {
            ProjectId = project.Id,
            TargetId = target.Id,
            Name = "Browse and search",
            Definition = JsonSerializer.Serialize(definition, ScenariosController.DefinitionJson),
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.AddRange(project, target, scenario);
        await db.SaveChangesAsync();
    }

    private static async Task<AppUser> EnsureUserAsync(
        UserManager<AppUser> users, ILogger logger, string email, string displayName, string password, string role)
    {
        if (await users.FindByEmailAsync(email) is { } existing)
        {
            return existing;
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
        return user;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Seeded user {UserId} with role {Role}")]
    private static partial void LogSeeded(ILogger logger, Guid userId, string role);
}
