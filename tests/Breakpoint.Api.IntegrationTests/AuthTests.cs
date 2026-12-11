using System.Net;
using Breakpoint.Api.IntegrationTests.Infrastructure;

namespace Breakpoint.Api.IntegrationTests;

public sealed class AuthTests(SqlServerFixture sql)
{
    [Fact]
    public async Task Me_returns_401_for_anonymous_request()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/auth/me", TestContext.Current.CancellationToken);

        // 401, not a 302 redirect to a login page: the SPA decides where to navigate (FR-01 AC5).
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Api_endpoints_require_authentication_by_default()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/does-not-exist", TestContext.Current.CancellationToken);

        // Fallback policy: even unknown API routes don't reveal anything to anonymous callers (§17).
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
