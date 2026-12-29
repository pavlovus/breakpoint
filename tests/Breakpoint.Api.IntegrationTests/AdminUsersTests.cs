using System.Net;
using System.Net.Http.Json;
using Breakpoint.Api.Data;
using Breakpoint.Api.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Breakpoint.Api.IntegrationTests;

public sealed class AdminUsersTests(SqlServerFixture sql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Admin_creates_a_user_who_can_then_log_in()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (admin, _) = await factory.LoginAsNewUserAsync(Roles.Admin);
        var email = $"{Guid.NewGuid():N}@test.local";

        var created = await admin.PostAsJsonAsync("/api/admin/users", new { email, displayName = "New", password = ApiFactory.Password }, Ct);
        using var newUser = factory.CreateBrowserClient();
        var login = await newUser.LoginAsync(email, ApiFactory.Password);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        admin.Dispose();
    }

    [Fact]
    public async Task Creating_a_user_is_audited_without_the_email_and_a_rejected_one_is_not()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (admin, adminUser) = await factory.LoginAsNewUserAsync(Roles.Admin);
        var email = $"{Guid.NewGuid():N}@test.local";

        await admin.PostAsJsonAsync("/api/admin/users", new { email, displayName = "X", password = "short" }, Ct);
        var created = await admin.PostAsJsonAsync("/api/admin/users", new { email, displayName = "New", password = ApiFactory.Password, isAdmin = true }, Ct);
        var userId = (await created.Content.ReadFromJsonAsync<CreatedUser>(Ct))!.Id;

        await using var scope = factory.Services.CreateAsyncScope();
        var entries = await scope.ServiceProvider.GetRequiredService<AppDbContext>().AuditEntries
            .Where(a => a.UserId == adminUser.Id).ToListAsync(Ct);
        var entry = Assert.Single(entries);
        Assert.Equal(("user.create", "AppUser", userId.ToString()), (entry.Action, entry.EntityType, entry.EntityId));
        Assert.Equal("""{"isAdmin":true}""", entry.Details);
        admin.Dispose();
    }

    private sealed record CreatedUser(Guid Id);

    [Fact]
    public async Task User_cannot_create_users()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (client, _) = await factory.LoginAsNewUserAsync(Roles.User);

        var response = await client.PostAsJsonAsync(
            "/api/admin/users", new { email = $"{Guid.NewGuid():N}@test.local", displayName = "X", password = ApiFactory.Password }, Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        client.Dispose();
    }

    [Fact]
    public async Task Anonymous_cannot_create_users()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        using var client = factory.CreateBrowserClient();
        await client.GetAsync("/api/auth/antiforgery", Ct);

        var response = await client.PostAsJsonAsync(
            "/api/admin/users", new { email = $"{Guid.NewGuid():N}@test.local", displayName = "X", password = ApiFactory.Password }, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Weak_password_is_a_validation_problem()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (admin, _) = await factory.LoginAsNewUserAsync(Roles.Admin);

        var response = await admin.PostAsJsonAsync(
            "/api/admin/users", new { email = $"{Guid.NewGuid():N}@test.local", displayName = "X", password = "short" }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("password", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        admin.Dispose();
    }

    [Fact]
    public async Task Bootstrap_settings_create_the_first_admin_at_startup()
    {
        var email = $"{Guid.NewGuid():N}@test.local";
        await using var factory = new ApiFactory(sql.ConnectionString, new Dictionary<string, string?>
        {
            ["Bootstrap:AdminEmail"] = email,
            ["Bootstrap:AdminPassword"] = ApiFactory.Password,
        });
        using var client = factory.CreateBrowserClient();

        var login = await client.LoginAsync(email, ApiFactory.Password);
        var users = await client.GetAsync("/api/admin/users", Ct);

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal(HttpStatusCode.OK, users.StatusCode);
    }
}
