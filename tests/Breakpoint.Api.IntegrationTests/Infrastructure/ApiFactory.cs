using System.Net;
using Breakpoint.Api.Data;
using Breakpoint.Api.Data.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Breakpoint.Api.IntegrationTests.Infrastructure;

/// <summary>The real API in memory, pointed at the given database.</summary>
public sealed class ApiFactory(
    string connectionString,
    IReadOnlyDictionary<string, string?>? settings = null,
    Action<IServiceCollection>? services = null)
    : WebApplicationFactory<Program>
{
    /// <summary>Meets the Identity password policy (12+ chars, upper, lower, digit, symbol).</summary>
    public const string Password = "Correct-Horse-42";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Default", connectionString);
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            builder.UseSetting(key, value);
        }

        if (services is not null)
        {
            builder.ConfigureTestServices(services);
        }
    }

    /// <summary>Settings that let the API reach a <see cref="FakeTargetServer"/> on loopback over http.</summary>
    public static Dictionary<string, string?> LocalTargetSettings(int port, bool allowLoopback = true) => new()
    {
        ["Targets:AllowHttp"] = "true",
        ["Targets:AllowLoopback"] = allowLoopback ? "true" : "false",
        ["Targets:AllowedPorts:0"] = "443",
        ["Targets:AllowedPorts:1"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    /// <summary>
    /// A client that behaves like the SPA: keeps cookies and copies <c>XSRF-TOKEN</c> into the
    /// <c>X-XSRF-TOKEN</c> header of unsafe requests. https, because the auth cookie is Secure-only.
    /// </summary>
    public HttpClient CreateBrowserClient(bool sendAntiforgeryHeader = true) =>
        CreateDefaultClient(new Uri("https://localhost"), new BrowserHandler(sendAntiforgeryHeader, new CookieContainer()));

    /// <summary>Like <see cref="CreateBrowserClient(bool)"/>, with the cookie jar in the caller's hands (e.g. for a WebSocket).</summary>
    public HttpClient CreateBrowserClient(CookieContainer cookies) =>
        CreateDefaultClient(new Uri("https://localhost"), new BrowserHandler(true, cookies));

    /// <summary>Creates a user directly through Identity (no API), with a unique email.</summary>
    public async Task<AppUser> CreateUserAsync(string role = Roles.User)
    {
        await using var scope = Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var email = $"{Guid.NewGuid():N}@test.local";
        var user = new AppUser { UserName = email, Email = email, EmailConfirmed = true, DisplayName = "Test " + role };
        Check(await users.CreateAsync(user, Password));
        Check(await users.AddToRoleAsync(user, role));
        return user;
    }

    /// <summary>A browser client already logged in as a new user with the given role.</summary>
    public async Task<(HttpClient Client, AppUser User)> LoginAsNewUserAsync(string role = Roles.User)
    {
        var user = await CreateUserAsync(role);
        var client = CreateBrowserClient();
        var response = await client.LoginAsync(user.Email!, Password);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (client, user);
    }

    private static void Check(IdentityResult result) =>
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Description)));

    private sealed class BrowserHandler(bool sendAntiforgeryHeader, CookieContainer cookies) : DelegatingHandler
    {
        private readonly CookieContainer _cookies = cookies;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var cookieHeader = _cookies.GetCookieHeader(uri);
            if (cookieHeader.Length > 0)
            {
                request.Headers.Add("Cookie", cookieHeader);
            }

            var token = _cookies.GetCookies(uri)["XSRF-TOKEN"]?.Value;
            if (sendAntiforgeryHeader && token is not null && !IsSafe(request.Method))
            {
                request.Headers.Add("X-XSRF-TOKEN", token);
            }

            var response = await base.SendAsync(request, cancellationToken);
            if (response.Headers.TryGetValues("Set-Cookie", out var setCookies))
            {
                foreach (var setCookie in setCookies)
                {
                    _cookies.SetCookies(uri, setCookie);
                }
            }

            return response;
        }

        private static bool IsSafe(HttpMethod method) =>
            method == HttpMethod.Get || method == HttpMethod.Head || method == HttpMethod.Options;
    }
}
