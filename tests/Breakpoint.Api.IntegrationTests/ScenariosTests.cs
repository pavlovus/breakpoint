using System.Net;
using System.Net.Http.Json;
using Breakpoint.Api.IntegrationTests.Infrastructure;

namespace Breakpoint.Api.IntegrationTests;

public sealed class ScenariosTests(SqlServerFixture sql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Definition(int virtualUsers = 20, string path = "/api/products") => new
    {
        steps = new object[]
        {
            new { name = "Products", method = "GET", path },
            new { name = "Search", method = "GET", path = "/api/products/search?q=Model", thinkTimeMs = 200 },
        },
        stages = new object[] { new { durationSeconds = 30, targetVirtualUsers = virtualUsers }, new { durationSeconds = 60, targetVirtualUsers = virtualUsers } },
        requestTimeoutSeconds = 10,
        thresholds = new { p95LatencyMs = 500, maxErrorRatePercent = 1 },
    };

    [Fact]
    public async Task Owner_can_create_read_update_and_delete_a_scenario()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        var (projectId, targetId) = await CreateProjectWithTargetAsync(client);

        var created = await client.PostAsJsonAsync($"/api/projects/{projectId}/scenarios", new { name = "Browse", targetId, definition = Definition() }, Ct);
        var scenario = await created.Content.ReadFromJsonAsync<ScenarioDto>(Ct);
        var updated = await client.PutAsJsonAsync(
            $"/api/scenarios/{scenario!.Id}", new { name = "Browse more", targetId, definition = Definition(virtualUsers: 50), version = 1 }, Ct);
        var afterUpdate = await updated.Content.ReadFromJsonAsync<ScenarioDto>(Ct);
        var list = await client.GetFromJsonAsync<List<ScenarioSummaryDto>>($"/api/projects/{projectId}/scenarios", Ct);
        var deleted = await client.DeleteAsync($"/api/scenarios/{scenario.Id}", Ct);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(1, scenario.Version);
        Assert.Equal(90, scenario.TotalDurationSeconds);
        Assert.Equal(2, scenario.Definition.Steps.Count);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal(2, afterUpdate!.Version);
        Assert.Equal(50, afterUpdate.PeakVirtualUsers);
        Assert.Equal("Browse more", Assert.Single(list!).Name);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    [Fact]
    public async Task Invalid_definition_returns_field_level_errors()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        var (projectId, targetId) = await CreateProjectWithTargetAsync(client);

        var response = await client.PostAsJsonAsync(
            $"/api/projects/{projectId}/scenarios", new { name = "Bad", targetId, definition = Definition(virtualUsers: 500, path: "//evil.example") }, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("definition.steps[0].path", body, StringComparison.Ordinal);
        Assert.Contains("definition.stages[0].targetVirtualUsers", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Extractions_are_stored_by_name_and_checked()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        var (projectId, targetId) = await CreateProjectWithTargetAsync(client);
        object Body(string placeholder) => new
        {
            name = "Login flow",
            targetId,
            definition = new
            {
                steps = new object[]
                {
                    new { name = "Login", method = "POST", path = "/login", extract = new[] { new { name = "token", source = "JsonBody", expression = "data.token" } } },
                    new { name = "Use", method = "GET", path = $"/me?t={placeholder}" },
                },
                stages = new[] { new { durationSeconds = 10, targetVirtualUsers = 1 } },
            },
        };

        var created = await client.PostAsJsonAsync($"/api/projects/{projectId}/scenarios", Body("{{token}}"), Ct);
        var refused = await client.PostAsJsonAsync($"/api/projects/{projectId}/scenarios", Body("{{other}}"), Ct);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Contains("""{"name":"token","source":"JsonBody","expression":"data.token"}""", await created.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("definition.steps[1].path", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Caps_come_from_configuration()
    {
        await using var factory = new ApiFactory(sql.ConnectionString, new Dictionary<string, string?> { ["Safety:MaxVirtualUsers"] = "10" });
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        var (projectId, targetId) = await CreateProjectWithTargetAsync(client);

        var response = await client.PostAsJsonAsync($"/api/projects/{projectId}/scenarios", new { name = "X", targetId, definition = Definition(virtualUsers: 20) }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Stale_version_is_a_conflict()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        var (projectId, targetId) = await CreateProjectWithTargetAsync(client);
        var scenario = await (await client.PostAsJsonAsync($"/api/projects/{projectId}/scenarios", new { name = "S", targetId, definition = Definition() }, Ct))
            .Content.ReadFromJsonAsync<ScenarioDto>(Ct);
        await client.PutAsJsonAsync($"/api/scenarios/{scenario!.Id}", new { name = "Tab A", targetId, definition = Definition(), version = 1 }, Ct);

        var staleTab = await client.PutAsJsonAsync($"/api/scenarios/{scenario.Id}", new { name = "Tab B", targetId, definition = Definition(), version = 1 }, Ct);

        Assert.Equal(HttpStatusCode.Conflict, staleTab.StatusCode);
    }

    [Fact]
    public async Task Target_must_belong_to_the_same_project()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (client, _) = await factory.LoginAsNewUserAsync();
        var (other, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        using var _other = other;
        var (projectId, _) = await CreateProjectWithTargetAsync(client);
        var (_, ownSecondProjectTarget) = await CreateProjectWithTargetAsync(client);
        var (_, foreignTarget) = await CreateProjectWithTargetAsync(other);

        var crossProject = await client.PostAsJsonAsync(
            $"/api/projects/{projectId}/scenarios", new { name = "X", targetId = ownSecondProjectTarget, definition = Definition() }, Ct);
        var foreign = await client.PostAsJsonAsync(
            $"/api/projects/{projectId}/scenarios", new { name = "X", targetId = foreignTarget, definition = Definition() }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, crossProject.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, foreign.StatusCode);
    }

    [Fact]
    public async Task Another_users_scenarios_are_invisible_and_untouchable()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (owner, _) = await factory.LoginAsNewUserAsync();
        var (other, _) = await factory.LoginAsNewUserAsync();
        using var _owner = owner;
        using var _other = other;
        var (projectId, targetId) = await CreateProjectWithTargetAsync(owner);
        var scenario = await (await owner.PostAsJsonAsync($"/api/projects/{projectId}/scenarios", new { name = "S", targetId, definition = Definition() }, Ct))
            .Content.ReadFromJsonAsync<ScenarioDto>(Ct);

        var list = await other.GetAsync($"/api/projects/{projectId}/scenarios", Ct);
        var create = await other.PostAsJsonAsync($"/api/projects/{projectId}/scenarios", new { name = "X", targetId, definition = Definition() }, Ct);
        var get = await other.GetAsync($"/api/scenarios/{scenario!.Id}", Ct);
        var update = await other.PutAsJsonAsync($"/api/scenarios/{scenario.Id}", new { name = "X", targetId, definition = Definition(), version = 1 }, Ct);
        var delete = await other.DeleteAsync($"/api/scenarios/{scenario.Id}", Ct);
        var stillThere = await owner.GetFromJsonAsync<ScenarioDto>($"/api/scenarios/{scenario.Id}", Ct);

        Assert.Equal(HttpStatusCode.NotFound, list.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, create.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, update.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Equal("S", stillThere!.Name);
    }

    [Fact]
    public async Task Target_with_scenarios_cannot_be_deleted_but_the_project_can()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        var (projectId, targetId) = await CreateProjectWithTargetAsync(client);
        await client.PostAsJsonAsync($"/api/projects/{projectId}/scenarios", new { name = "S", targetId, definition = Definition() }, Ct);

        var deleteTarget = await client.DeleteAsync($"/api/targets/{targetId}", Ct);
        var deleteProject = await client.DeleteAsync($"/api/projects/{projectId}", Ct);

        Assert.Equal(HttpStatusCode.Conflict, deleteTarget.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, deleteProject.StatusCode);
    }

    private static async Task<(Guid ProjectId, Guid TargetId)> CreateProjectWithTargetAsync(HttpClient client)
    {
        var projectId = await TargetsTests.CreateProjectAsync(client);
        var target = await TargetsTests.CreateTargetAsync(client, projectId, "https://shop.example.com");
        return (projectId, target.Id);
    }

    private sealed record StepDto(string Name, string Method, string Path);

    private sealed record DefinitionDto(IReadOnlyList<StepDto> Steps);

    private sealed record ScenarioDto(Guid Id, string Name, int Version, int TotalDurationSeconds, int PeakVirtualUsers, DefinitionDto Definition);

    private sealed record ScenarioSummaryDto(Guid Id, string Name, int Version);
}
