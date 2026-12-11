using System.Net;
using System.Net.Http.Json;
using Breakpoint.Api.Data;
using Breakpoint.Api.IntegrationTests.Infrastructure;

namespace Breakpoint.Api.IntegrationTests;

public sealed class ProjectsTests(SqlServerFixture sql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Owner_can_create_list_rename_and_delete_a_project()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;

        var created = await client.PostAsJsonAsync("/api/projects", new { name = "Shop" }, Ct);
        var project = await created.Content.ReadFromJsonAsync<ProjectDto>(Ct);
        var renamed = await client.PutAsJsonAsync($"/api/projects/{project!.Id}", new { name = "Shop v2" }, Ct);
        var list = await client.GetFromJsonAsync<List<ProjectDto>>("/api/projects", Ct);
        var deleted = await client.DeleteAsync($"/api/projects/{project.Id}", Ct);
        var afterDelete = await client.GetAsync($"/api/projects/{project.Id}", Ct);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        Assert.Equal("Shop v2", Assert.Single(list!).Name);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, afterDelete.StatusCode);
    }

    [Fact]
    public async Task Empty_name_is_a_validation_problem()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;

        var response = await client.PostAsJsonAsync("/api/projects", new { name = "  " }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Another_users_project_is_invisible_and_untouchable()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (owner, _) = await factory.LoginAsNewUserAsync();
        var (other, _) = await factory.LoginAsNewUserAsync();
        using var _owner = owner;
        using var _other = other;
        var project = await (await owner.PostAsJsonAsync("/api/projects", new { name = "Private" }, Ct))
            .Content.ReadFromJsonAsync<ProjectDto>(Ct);

        var list = await other.GetFromJsonAsync<List<ProjectDto>>("/api/projects", Ct);
        var get = await other.GetAsync($"/api/projects/{project!.Id}", Ct);
        var rename = await other.PutAsJsonAsync($"/api/projects/{project.Id}", new { name = "Hacked" }, Ct);
        var delete = await other.DeleteAsync($"/api/projects/{project.Id}", Ct);
        var stillThere = await owner.GetFromJsonAsync<ProjectDto>($"/api/projects/{project.Id}", Ct);

        // FR-02 AC2: 404, not 403, so ids of other users' projects can't even be confirmed.
        Assert.DoesNotContain(list!, p => p.Id == project.Id);
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, rename.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Equal("Private", stillThere!.Name);
    }

    [Fact]
    public async Task Admin_reads_all_projects_through_the_admin_endpoint_only()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (owner, user) = await factory.LoginAsNewUserAsync();
        var (admin, _) = await factory.LoginAsNewUserAsync(Roles.Admin);
        using var _owner = owner;
        using var _admin = admin;
        var project = await (await owner.PostAsJsonAsync("/api/projects", new { name = "Audited" }, Ct))
            .Content.ReadFromJsonAsync<ProjectDto>(Ct);

        var adminList = await admin.GetFromJsonAsync<List<AdminProjectDto>>("/api/admin/projects", Ct);
        var adminOwnList = await admin.GetFromJsonAsync<List<ProjectDto>>("/api/projects", Ct);
        var adminRename = await admin.PutAsJsonAsync($"/api/projects/{project!.Id}", new { name = "Changed" }, Ct);
        var userAdminList = await owner.GetAsync("/api/admin/projects", Ct);

        Assert.Contains(adminList!, p => p.Id == project.Id && p.OwnerId == user.Id);
        // The regular endpoints stay owner-scoped for admins too: no silent modification (FR-02 AC3).
        Assert.DoesNotContain(adminOwnList!, p => p.Id == project.Id);
        Assert.Equal(HttpStatusCode.NotFound, adminRename.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, userAdminList.StatusCode);
    }

    private sealed record ProjectDto(Guid Id, string Name);

    private sealed record AdminProjectDto(Guid Id, string Name, Guid OwnerId);
}
