using System.Net;
using Breakpoint.Api.IntegrationTests.Infrastructure;

namespace Breakpoint.Api.IntegrationTests;

public sealed class HealthTests(SqlServerFixture sql)
{
    [Fact]
    public async Task Live_returns_200_without_authentication()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Ready_returns_200_when_database_is_reachable()
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Ready_returns_503_when_database_is_unreachable()
    {
        // Port 1 on localhost: nothing listens there, the connection is refused immediately.
        await using var factory = new ApiFactory("Server=tcp:127.0.0.1,1;Database=x;User Id=x;Password=x;Encrypt=False;Connect Timeout=2");
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task Live_does_not_touch_the_database()
    {
        // ADR-031: the App Service probe hits /health/live every minute; it must not wake the serverless DB.
        await using var factory = new ApiFactory("Server=tcp:127.0.0.1,1;Database=x;User Id=x;Password=x;Encrypt=False;Connect Timeout=2");
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
