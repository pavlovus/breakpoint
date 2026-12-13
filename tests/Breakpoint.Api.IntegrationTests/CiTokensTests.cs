using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Breakpoint.Api.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>Creating, listing and revoking CI tokens (FR-10 AC1) and their owner isolation (FR-02 AC2).</summary>
public sealed class CiTokensTests(SqlServerFixture sql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_token_is_shown_once_and_only_its_hash_is_stored()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (client, user) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        var projectId = await TargetsTests.CreateProjectAsync(client);

        var response = await client.PostAsJsonAsync($"/api/projects/{projectId}/ci-tokens", new { name = "  main pipeline " }, Ct);
        var created = await response.Content.ReadFromJsonAsync<CreatedDto>(Ct);
        var listJson = await client.GetStringAsync($"/api/projects/{projectId}/ci-tokens", Ct);
        var list = await client.GetFromJsonAsync<List<CiTokenDto>>($"/api/projects/{projectId}/ci-tokens", Ct);
        var (stored, audit) = await WithDbAsync(factory, async db => (
            await db.CiTokens.IgnoreQueryFilters().SingleAsync(t => t.ProjectId == projectId, Ct),
            await db.AuditEntries.SingleAsync(a => a.EntityId == created!.CiToken.Id.ToString(), Ct)));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Matches("^bp_[0-9a-f]{12}_[A-Za-z0-9_-]{43}$", created!.Token);
        Assert.Equal(created.Token[3..15], created.CiToken.Prefix);
        Assert.Equal("main pipeline", created.CiToken.Name);
        Assert.Equal(created.CiToken, Assert.Single(list!));
        Assert.DoesNotContain(created.Token[16..], listJson, StringComparison.Ordinal);
        Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(created.Token)), stored.SecretHash);
        Assert.Equal(("citoken.create", user.Id), (audit.Action, audit.UserId));
        Assert.DoesNotContain(created.Token[16..], audit.Details, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Revoking_marks_the_token_once_and_keeps_it_in_the_list()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        var projectId = await TargetsTests.CreateProjectAsync(client);
        var created = await CreateAsync(client, projectId);

        var first = await client.DeleteAsync($"/api/ci-tokens/{created.CiToken.Id}", Ct);
        var second = await client.DeleteAsync($"/api/ci-tokens/{created.CiToken.Id}", Ct);
        var token = Assert.Single((await client.GetFromJsonAsync<List<CiTokenDto>>($"/api/projects/{projectId}/ci-tokens", Ct))!);
        var revocations = await WithDbAsync(factory, db => db.AuditEntries.CountAsync(a => a.EntityId == created.CiToken.Id.ToString() && a.Action == "citoken.revoke", Ct));

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
        Assert.NotNull(token.RevokedAt);
        Assert.Equal(1, revocations);
    }

    [Fact]
    public async Task Another_users_tokens_are_invisible_and_untouchable()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (owner, _) = await factory.LoginAsNewUserAsync();
        var (other, _) = await factory.LoginAsNewUserAsync();
        using var _owner = owner;
        using var _other = other;
        var projectId = await TargetsTests.CreateProjectAsync(owner);
        var created = await CreateAsync(owner, projectId);

        var list = await other.GetAsync($"/api/projects/{projectId}/ci-tokens", Ct);
        var create = await other.PostAsJsonAsync($"/api/projects/{projectId}/ci-tokens", new { name = "mine now" }, Ct);
        var revoke = await other.DeleteAsync($"/api/ci-tokens/{created.CiToken.Id}", Ct);
        var tokens = await owner.GetFromJsonAsync<List<CiTokenDto>>($"/api/projects/{projectId}/ci-tokens", Ct);

        Assert.Equal(HttpStatusCode.NotFound, list.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, create.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, revoke.StatusCode);
        Assert.Null(Assert.Single(tokens!).RevokedAt);
    }

    [Fact]
    public async Task A_project_has_at_most_20_active_tokens()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        var projectId = await TargetsTests.CreateProjectAsync(client);
        var tokens = new List<CreatedDto>();
        for (var i = 0; i < 20; i++)
        {
            tokens.Add(await CreateAsync(client, projectId));
        }

        var refused = await client.PostAsJsonAsync($"/api/projects/{projectId}/ci-tokens", new { name = "21st" }, Ct);
        (await client.DeleteAsync($"/api/ci-tokens/{tokens[0].CiToken.Id}", Ct)).EnsureSuccessStatusCode();
        var allowed = await client.PostAsJsonAsync($"/api/projects/{projectId}/ci-tokens", new { name = "21st" }, Ct);

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Created, allowed.StatusCode);
    }

    [Fact]
    public async Task Creating_needs_a_name_and_the_antiforgery_header()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var user = await factory.CreateUserAsync();
        using var client = factory.CreateBrowserClient();
        var login = await client.LoginAsync(user.Email!, ApiFactory.Password);
        var projectId = await TargetsTests.CreateProjectAsync(client);
        // The user's own session cookie, but none of the antiforgery cookie/header pair: a cross-site POST.
        var authCookie = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("bp_auth=", StringComparison.Ordinal)).Split(';')[0];
        using var noHeader = factory.CreateBrowserClient(sendAntiforgeryHeader: false);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/projects/{projectId}/ci-tokens") { Content = JsonContent.Create(new { name = "x" }) };
        request.Headers.Add("Cookie", authCookie);

        var blank = await client.PostAsJsonAsync($"/api/projects/{projectId}/ci-tokens", new { name = "  " }, Ct);
        var forged = await noHeader.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.Equal(0, await WithDbAsync(factory, db => db.CiTokens.IgnoreQueryFilters().CountAsync(t => t.ProjectId == projectId, Ct)));
    }

    internal static async Task<CreatedDto> CreateAsync(HttpClient client, Guid projectId, string name = "pipeline")
    {
        var response = await client.PostAsJsonAsync($"/api/projects/{projectId}/ci-tokens", new { name }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CreatedDto>(Ct))!;
    }

    private static async Task<T> WithDbAsync<T>(ApiFactory factory, Func<Breakpoint.Api.Data.AppDbContext, Task<T>> action)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<Breakpoint.Api.Data.AppDbContext>());
    }

    internal sealed record CiTokenDto(Guid Id, Guid ProjectId, string Name, string Prefix, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt, DateTimeOffset? RevokedAt);

    internal sealed record CreatedDto(CiTokenDto CiToken, string Token);
}
