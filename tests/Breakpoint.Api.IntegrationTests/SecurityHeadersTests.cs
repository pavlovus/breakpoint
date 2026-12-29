using System.Net;
using Breakpoint.Api.Infrastructure;
using Breakpoint.Api.IntegrationTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>§17, ADR-045: the headers are on every response, whatever produced it.</summary>
public sealed class SecurityHeadersTests(SqlServerFixture sql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/health/live", HttpStatusCode.OK)]
    [InlineData("/api/auth/me", HttpStatusCode.Unauthorized)]
    [InlineData("/api/shared/bps_unknown", HttpStatusCode.NotFound)]
    public async Task Every_response_carries_the_security_headers(string path, HttpStatusCode expected)
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(path, Ct);

        Assert.Equal(expected, response.StatusCode);
        AssertSecurityHeaders(response);
    }

    [Fact]
    public async Task An_unhandled_exception_does_not_strip_them()
    {
        // The exception handler clears the response's headers before it writes the 500.
        await using var factory = new ApiFactory(sql.ConnectionString, services: services =>
            services.AddScoped<ICurrentUser>(_ => throw new InvalidOperationException("Test")));
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/shared/bps_unknown", Ct);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        AssertSecurityHeaders(response);
    }

    [Fact]
    public async Task Https_responses_ask_the_browser_to_stay_on_https()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        // Not localhost: the HSTS middleware skips it.
        using var client = factory.CreateDefaultClient(new Uri("https://breakpoint.example.com"));

        var response = await client.GetAsync("/health/live", Ct);

        Assert.Equal("max-age=31536000", Assert.Single(response.Headers.GetValues("Strict-Transport-Security")));
    }

    private static void AssertSecurityHeaders(HttpResponseMessage response)
    {
        var policy = Assert.Single(response.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("default-src 'self'", policy, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", policy, StringComparison.Ordinal);
        Assert.DoesNotContain("unsafe-", policy, StringComparison.Ordinal);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
    }
}
