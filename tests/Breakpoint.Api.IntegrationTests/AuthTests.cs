using System.Net;
using System.Net.Http.Json;
using Breakpoint.Api.Data;
using Breakpoint.Api.IntegrationTests.Infrastructure;

namespace Breakpoint.Api.IntegrationTests;

public sealed class AuthTests(SqlServerFixture sql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Me_returns_401_for_anonymous_request()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        using var client = factory.CreateBrowserClient();

        var response = await client.GetAsync("/api/auth/me", Ct);

        // 401, not a 302 redirect to a login page: the SPA decides where to navigate (FR-01 AC5).
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Api_endpoints_require_authentication_by_default()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        using var client = factory.CreateBrowserClient();

        var response = await client.GetAsync("/api/does-not-exist", Ct);

        // Fallback policy: even unknown API routes don't reveal anything to anonymous callers (§17).
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_with_valid_credentials_returns_the_user_and_starts_a_session()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var user = await factory.CreateUserAsync();
        using var client = factory.CreateBrowserClient();

        var login = await client.LoginAsync(user.Email!, ApiFactory.Password);
        var me = await client.GetFromJsonAsync<MeDto>("/api/auth/me", Ct);

        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal(user.Id, me!.Id);
        Assert.Equal([Roles.User], me.Roles);
    }

    [Fact]
    public async Task Auth_cookie_is_http_only_secure_and_same_site_strict()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var user = await factory.CreateUserAsync();
        using var client = factory.CreateBrowserClient();

        var login = await client.LoginAsync(user.Email!, ApiFactory.Password);

        var authCookie = Assert.Single(login.Headers.GetValues("Set-Cookie"), c => c.StartsWith("bp_auth=", StringComparison.Ordinal));
        Assert.Contains("httponly", authCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", authCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", authCookie, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Login_with_wrong_password_and_unknown_email_look_the_same()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var user = await factory.CreateUserAsync();
        using var client = factory.CreateBrowserClient();

        var wrongPassword = await client.LoginAsync(user.Email!, "Wrong-Password-1");
        var unknownEmail = await client.LoginAsync("nobody@test.local", "Wrong-Password-1");

        Assert.Equal(HttpStatusCode.Unauthorized, wrongPassword.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknownEmail.StatusCode);
        var a = await wrongPassword.Content.ReadFromJsonAsync<ProblemDto>(Ct);
        var b = await unknownEmail.Content.ReadFromJsonAsync<ProblemDto>(Ct);
        Assert.Equal(a, b);
    }

    [Fact]
    public async Task Five_failed_logins_lock_the_account_even_for_the_right_password()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var user = await factory.CreateUserAsync();
        using var client = factory.CreateBrowserClient();

        for (var attempt = 0; attempt < 5; attempt++)
        {
            await client.LoginAsync(user.Email!, "Wrong-Password-1");
        }

        var correct = await client.LoginAsync(user.Email!, ApiFactory.Password);

        Assert.Equal(HttpStatusCode.Unauthorized, correct.StatusCode);
        Assert.Contains("locked", await correct.Content.ReadAsStringAsync(Ct), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Login_is_rate_limited_per_client()
    {
        await using var factory = new ApiFactory(sql.ConnectionString, new Dictionary<string, string?>
        {
            ["RateLimiting:LoginPermitsPerMinute"] = "3",
        });
        using var client = factory.CreateBrowserClient();

        var statuses = new List<HttpStatusCode>();
        for (var attempt = 0; attempt < 4; attempt++)
        {
            statuses.Add((await client.LoginAsync("nobody@test.local", "Wrong-Password-1")).StatusCode);
        }

        Assert.Equal(
            [HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests],
            statuses);
    }

    [Fact]
    public async Task Login_without_antiforgery_header_is_rejected()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var user = await factory.CreateUserAsync();
        using var client = factory.CreateBrowserClient(sendAntiforgeryHeader: false);

        var response = await client.LoginAsync(user.Email!, ApiFactory.Password);

        // Login CSRF: a foreign page must not be able to sign the browser into the attacker's account.
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Unsafe_request_of_a_logged_in_user_without_antiforgery_header_is_rejected()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var user = await factory.CreateUserAsync();
        using var client = factory.CreateBrowserClient(sendAntiforgeryHeader: false);
        using var withHeader = factory.CreateBrowserClient();
        // Log in with a client that sends the header, then reuse only its cookies without the header.
        var login = await withHeader.LoginAsync(user.Email!, ApiFactory.Password);
        var authCookie = login.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("bp_auth=", StringComparison.Ordinal)).Split(';')[0];
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        request.Headers.Add("Cookie", authCookie);

        var response = await client.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Logout_ends_the_session()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var (client, _) = await factory.LoginAsNewUserAsync();

        var logout = await client.PostAsync("/api/auth/logout", null, Ct);
        var me = await client.GetAsync("/api/auth/me", Ct);

        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
        client.Dispose();
    }

    [Fact]
    public async Task Registration_endpoint_does_not_exist()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        using var client = factory.CreateBrowserClient();
        await client.GetAsync("/api/auth/antiforgery", Ct);

        var response = await client.PostAsJsonAsync("/api/auth/register", new { email = "x@test.local", password = ApiFactory.Password }, Ct);

        // FR-01 AC2: closed registration. Anonymous → 401 from the fallback policy, never 2xx.
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private sealed record ProblemDto(int Status, string Title);

    private sealed record MeDto(Guid Id, string Email, string DisplayName, IReadOnlyList<string> Roles);
}
