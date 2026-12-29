using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Breakpoint.Api.Features.Targets;
using Breakpoint.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Breakpoint.Api.IntegrationTests;

public sealed class TargetsTests(SqlServerFixture sql)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Creating_a_target_returns_a_random_token_and_instructions()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        var projectId = await CreateProjectAsync(client);

        var a = await CreateTargetAsync(client, projectId, "https://shop.example.com");
        var b = await CreateTargetAsync(client, projectId, "https://other.example.com");

        Assert.Equal("Unverified", a.Status);
        Assert.StartsWith("bpv_", a.Verification.FileContent, StringComparison.Ordinal);
        Assert.True(a.Verification.FileContent.Length >= 4 + 43); // 256 bits base64url
        Assert.NotEqual(a.Verification.FileContent, b.Verification.FileContent);
        Assert.Equal("https://shop.example.com/.well-known/breakpoint-verification.txt", a.Verification.FileUrl);
    }

    [Theory]
    [InlineData("HTTPS://Shop.Example.COM/", "https://shop.example.com")]
    [InlineData("https://shop.example.com:443", "https://shop.example.com")]
    [InlineData("https://bücher.example", "https://xn--bcher-kva.example")]
    public async Task Origin_is_stored_in_canonical_form(string input, string expected)
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;

        var target = await CreateTargetAsync(client, await CreateProjectAsync(client), input);

        Assert.Equal(expected, target.Origin);
    }

    [Theory]
    [InlineData("http://shop.example.com")]          // https only outside Development (FR-03 AC2)
    [InlineData("https://shop.example.com/api")]     // origin only, no path
    [InlineData("https://shop.example.com/?q=1")]
    [InlineData("https://shop.example.com:8443")]    // ports 443/80 only
    [InlineData("https://user:pw@shop.example.com")]
    [InlineData("https://10.0.0.5")]                  // private IP literal
    [InlineData("https://169.254.169.254")]           // Azure IMDS
    [InlineData("https://[::1]")]
    [InlineData("ftp://shop.example.com")]
    [InlineData("shop.example.com")]
    public async Task Invalid_origins_are_rejected(string origin)
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;

        var response = await client.PostAsJsonAsync($"/api/projects/{await CreateProjectAsync(client)}/targets", new { origin }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Duplicate_origin_in_the_same_project_is_a_conflict()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        var projectId = await CreateProjectAsync(client);
        await CreateTargetAsync(client, projectId, "https://shop.example.com");

        var response = await client.PostAsJsonAsync($"/api/projects/{projectId}/targets", new { origin = "https://SHOP.example.com/" }, Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Verification_succeeds_when_the_file_contains_the_token()
    {
        await using var site = await FakeTargetServer.StartAsync();
        await using var factory = new ApiFactory(sql.ConnectionString, ApiFactory.LocalTargetSettings(site.Port));
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        var target = await CreateTargetAsync(client, await CreateProjectAsync(client), site.HttpOrigin);
        site.ServeVerificationFile($"breakpoint-verification={target.Verification.FileContent}\n");

        var verified = await VerifyAsync(client, target.Id);

        Assert.Equal("Verified", verified.Status);
        Assert.Null(verified.LastVerificationError);
        Assert.Equal(TimeSpan.FromDays(30), verified.VerificationExpiresAt - verified.VerifiedAt);
    }

    [Fact]
    public async Task Missing_file_gives_a_readable_error()
    {
        await using var site = await FakeTargetServer.StartAsync();
        await using var factory = new ApiFactory(sql.ConnectionString, ApiFactory.LocalTargetSettings(site.Port));
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        var target = await CreateTargetAsync(client, await CreateProjectAsync(client), site.HttpOrigin);

        var result = await VerifyAsync(client, target.Id);

        Assert.Equal("Unverified", result.Status);
        Assert.Contains("returned 404", result.LastVerificationError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Wrong_token_is_a_mismatch()
    {
        await using var site = await FakeTargetServer.StartAsync();
        await using var factory = new ApiFactory(sql.ConnectionString, ApiFactory.LocalTargetSettings(site.Port));
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        var target = await CreateTargetAsync(client, await CreateProjectAsync(client), site.HttpOrigin);
        site.ServeVerificationFile("bpv_someone-elses-token");

        var result = await VerifyAsync(client, target.Id);

        Assert.Contains("Token mismatch", result.LastVerificationError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Redirects_are_not_followed()
    {
        await using var site = await FakeTargetServer.StartAsync();
        await using var factory = new ApiFactory(sql.ConnectionString, ApiFactory.LocalTargetSettings(site.Port));
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        var target = await CreateTargetAsync(client, await CreateProjectAsync(client), site.HttpOrigin);
        site.Handler = context =>
        {
            // Even a redirect to a path that would contain the right token must not be followed (FR-12 AC3).
            if (context.Request.Path == "/elsewhere")
            {
                return context.Response.WriteAsync(target.Verification.FileContent);
            }

            context.Response.Redirect("/elsewhere");
            return Task.CompletedTask;
        };

        var result = await VerifyAsync(client, target.Id);

        Assert.Equal("Unverified", result.Status);
        Assert.Contains("Redirects are not followed", result.LastVerificationError, StringComparison.Ordinal);
        Assert.DoesNotContain("/elsewhere", site.RequestedPaths);
    }

    [Fact]
    public async Task Files_larger_than_1_KB_are_rejected()
    {
        await using var site = await FakeTargetServer.StartAsync();
        await using var factory = new ApiFactory(sql.ConnectionString, ApiFactory.LocalTargetSettings(site.Port));
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        var target = await CreateTargetAsync(client, await CreateProjectAsync(client), site.HttpOrigin);
        site.ServeVerificationFile(target.Verification.FileContent + new string('x', 2000));

        var result = await VerifyAsync(client, target.Id);

        Assert.Contains("larger than 1024 bytes", result.LastVerificationError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Verifier_goes_through_the_ssrf_guard()
    {
        // FR-03 AC5: the same guard as load traffic. Loopback is NOT allowed here, so "localhost"
        // (a host name, accepted at creation) must be refused at connect time.
        await using var site = await FakeTargetServer.StartAsync();
        await using var factory = new ApiFactory(sql.ConnectionString, ApiFactory.LocalTargetSettings(site.Port, allowLoopback: false));
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        var target = await CreateTargetAsync(client, await CreateProjectAsync(client), $"http://localhost:{site.Port}");
        site.ServeVerificationFile(target.Verification.FileContent);

        var result = await VerifyAsync(client, target.Id);

        Assert.Equal("Unverified", result.Status);
        Assert.Contains("not a public address", result.LastVerificationError, StringComparison.Ordinal);
        Assert.Empty(site.RequestedPaths);
    }

    [Fact]
    public async Task Dns_verification_needs_the_record_of_exactly_this_host_and_an_answering_origin()
    {
        var dns = new FakeDns();
        var site = await FakeTargetServer.StartAsync(); // answers 404 to everything: enough, the file is not needed
        await using var factory = new ApiFactory(
            sql.ConnectionString, ApiFactory.LocalTargetSettings(site.Port), services => services.AddSingleton<IDnsTxtLookup>(dns));
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        var target = await CreateTargetAsync(client, await CreateProjectAsync(client), $"http://localhost:{site.Port}");
        Assert.Equal(("HttpFile", "_breakpoint-verify.localhost"), (target.Verification.Method, target.Verification.DnsName));

        var missing = await VerifyAsync(client, target.Id, "DnsTxt");
        dns.Records["_breakpoint-verify.localhost"] = ["v=spf1 -all", "bpv_someone-elses"];
        var wrong = await VerifyAsync(client, target.Id, "DnsTxt");
        dns.Records["_breakpoint-verify.localhost"] = ["v=spf1 -all", target.Verification.FileContent];
        var verified = await VerifyAsync(client, target.Id, "DnsTxt");
        var again = await VerifyAsync(client, target.Id); // keeps the method
        await site.DisposeAsync();
        var down = await VerifyAsync(client, target.Id);
        dns.Broken = true;
        var broken = await VerifyAsync(client, target.Id);

        Assert.Contains("There is no TXT record _breakpoint-verify.localhost", missing.LastVerificationError, StringComparison.Ordinal);
        Assert.Contains("Token mismatch", wrong.LastVerificationError, StringComparison.Ordinal);
        Assert.Equal(("Verified", "DnsTxt"), (verified.Status, verified.Verification.Method));
        Assert.Equal("Verified", again.Status);
        Assert.Equal("Unverified", down.Status);
        Assert.Contains("refused the connection", down.LastVerificationError, StringComparison.Ordinal);
        Assert.Contains("SERVFAIL", broken.LastVerificationError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dns_verification_is_not_enough_when_the_server_has_no_certificate_for_the_host()
    {
        // The attack ADR-052 is about: a name of one's own that points at somebody else's server.
        await using var site = await FakeTargetServer.StartAsync(https: true);
        var dns = new FakeDns();
        await using var factory = new ApiFactory(
            sql.ConnectionString, ApiFactory.LocalTargetSettings(site.Port), services => services.AddSingleton<IDnsTxtLookup>(dns));
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        var target = await CreateTargetAsync(client, await CreateProjectAsync(client), $"https://localhost:{site.Port}");
        dns.Records["_breakpoint-verify.localhost"] = [target.Verification.FileContent];

        var result = await VerifyAsync(client, target.Id, "DnsTxt");

        Assert.Equal("Unverified", result.Status);
        Assert.Contains("TLS handshake", result.LastVerificationError, StringComparison.Ordinal);
        Assert.Empty(site.RequestedPaths);
    }

    [Fact]
    public async Task Dns_verification_goes_through_the_ssrf_guard()
    {
        await using var site = await FakeTargetServer.StartAsync();
        var dns = new FakeDns();
        await using var factory = new ApiFactory(
            sql.ConnectionString, ApiFactory.LocalTargetSettings(site.Port, allowLoopback: false), services => services.AddSingleton<IDnsTxtLookup>(dns));
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        var projectId = await CreateProjectAsync(client);
        var byName = await CreateTargetAsync(client, projectId, $"http://localhost:{site.Port}");
        dns.Records["_breakpoint-verify.localhost"] = [byName.Verification.FileContent];

        var blocked = await VerifyAsync(client, byName.Id, "DnsTxt");

        Assert.Contains("not a public address", blocked.LastVerificationError, StringComparison.Ordinal);
        Assert.Empty(site.RequestedPaths);
    }

    [Fact]
    public async Task Dns_verification_is_refused_for_an_ip_address_and_an_unknown_method_is_a_400()
    {
        await using var site = await FakeTargetServer.StartAsync();
        await using var factory = new ApiFactory(
            sql.ConnectionString, ApiFactory.LocalTargetSettings(site.Port), services => services.AddSingleton<IDnsTxtLookup>(new FakeDns()));
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        var target = await CreateTargetAsync(client, await CreateProjectAsync(client), site.HttpOrigin);

        var refused = await VerifyAsync(client, target.Id, "DnsTxt");
        var unknown = await client.PostAsJsonAsync($"/api/targets/{target.Id}/verify", new { method = 7 }, Ct);

        Assert.Null(target.Verification.DnsName);
        Assert.Equal("Unverified", refused.Status);
        Assert.Contains("can't be verified by DNS", refused.LastVerificationError, StringComparison.Ordinal);
        Assert.Empty(site.RequestedPaths);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task Failed_reverification_clears_an_earlier_verification()
    {
        await using var site = await FakeTargetServer.StartAsync();
        await using var factory = new ApiFactory(sql.ConnectionString, ApiFactory.LocalTargetSettings(site.Port));
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        var target = await CreateTargetAsync(client, await CreateProjectAsync(client), site.HttpOrigin);
        site.ServeVerificationFile(target.Verification.FileContent);
        await VerifyAsync(client, target.Id);
        site.ServeVerificationFile("removed");

        var result = await VerifyAsync(client, target.Id);

        Assert.Equal("Unverified", result.Status);
        Assert.Null(result.VerifiedAt);
    }

    [Fact]
    public async Task Verification_expires_after_30_days()
    {
        var clock = new TestClock();
        await using var site = await FakeTargetServer.StartAsync();
        await using var factory = new ApiFactory(
            sql.ConnectionString, ApiFactory.LocalTargetSettings(site.Port), services => services.AddSingleton<TimeProvider>(clock));
        var (client, user) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        var target = await CreateTargetAsync(client, await CreateProjectAsync(client), site.HttpOrigin);
        site.ServeVerificationFile(target.Verification.FileContent);
        await VerifyAsync(client, target.Id);

        // The 8 h session cookie expires with the clock too, so log in again after moving it.
        clock.Advance(TimeSpan.FromDays(29));
        await client.LoginAsync(user.Email!, ApiFactory.Password);
        var day29 = await client.GetFromJsonAsync<TargetDto>($"/api/targets/{target.Id}", Json, Ct);
        clock.Advance(TimeSpan.FromDays(1));
        await client.LoginAsync(user.Email!, ApiFactory.Password);
        var day30 = await client.GetFromJsonAsync<TargetDto>($"/api/targets/{target.Id}", Json, Ct);

        Assert.Equal("Verified", day29!.Status);
        Assert.Equal("Expired", day30!.Status);
    }

    [Fact]
    public async Task Another_users_targets_are_invisible_and_untouchable()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (owner, _) = await factory.LoginAsNewUserAsync();
        var (other, _) = await factory.LoginAsNewUserAsync();
        using var _owner = owner;
        using var _other = other;
        var projectId = await CreateProjectAsync(owner);
        var target = await CreateTargetAsync(owner, projectId, "https://shop.example.com");

        var list = await other.GetAsync($"/api/projects/{projectId}/targets", Ct);
        var create = await other.PostAsJsonAsync($"/api/projects/{projectId}/targets", new { origin = "https://evil.example.com" }, Ct);
        var get = await other.GetAsync($"/api/targets/{target.Id}", Ct);
        var verify = await other.PostAsync($"/api/targets/{target.Id}/verify", null, Ct);
        var delete = await other.DeleteAsync($"/api/targets/{target.Id}", Ct);
        var stillThere = await owner.GetAsync($"/api/targets/{target.Id}", Ct);

        Assert.Equal(HttpStatusCode.NotFound, list.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, create.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, verify.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
        Assert.Equal(HttpStatusCode.OK, stillThere.StatusCode);
    }

    [Fact]
    public async Task Owner_can_delete_a_target()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (client, _) = await factory.LoginAsNewUserAsync();
        using var _client = client;
        var target = await CreateTargetAsync(client, await CreateProjectAsync(client), "https://shop.example.com");

        var delete = await client.DeleteAsync($"/api/targets/{target.Id}", Ct);
        var get = await client.GetAsync($"/api/targets/{target.Id}", Ct);

        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
    }

    internal static async Task<Guid> CreateProjectAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/projects", new { name = "P" }, Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<IdDto>(Ct))!.Id;
    }

    internal static async Task<TargetDto> CreateTargetAsync(HttpClient client, Guid projectId, string origin)
    {
        var response = await client.PostAsJsonAsync($"/api/projects/{projectId}/targets", new { origin }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TargetDto>(Json, Ct))!;
    }

    private static async Task<TargetDto> VerifyAsync(HttpClient client, Guid targetId, string? method = null)
    {
        var response = method is null
            ? await client.PostAsync($"/api/targets/{targetId}/verify", null, Ct)
            : await client.PostAsJsonAsync($"/api/targets/{targetId}/verify", new { method }, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TargetDto>(Json, Ct))!;
    }

    internal sealed record IdDto(Guid Id);

    internal sealed record InstructionsDto(string Method, string FileUrl, string FileContent, string? DnsName);

    internal sealed record TargetDto(
        Guid Id,
        string Origin,
        string Status,
        DateTimeOffset? VerifiedAt,
        DateTimeOffset? VerificationExpiresAt,
        string? LastVerificationError,
        InstructionsDto Verification);
}
