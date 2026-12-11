using System.Net;
using Slowshop.Api.IntegrationTests.Infrastructure;

namespace Slowshop.Api.IntegrationTests;

public sealed class VerificationAndHealthTests(SqlServerFixture sql)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Verification_file_contains_the_configured_token()
    {
        await using var factory = new SlowshopFactory(sql.ConnectionString, verificationToken: "bpv_test_token_123");
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/.well-known/breakpoint-verification.txt", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("bpv_test_token_123", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Verification_file_is_404_when_no_token_is_configured()
    {
        await using var factory = new SlowshopFactory(sql.ConnectionString);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/.well-known/breakpoint-verification.txt", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task Health_endpoints_return_200(string path)
    {
        await using var factory = new SlowshopFactory(sql.ConnectionString);
        using var client = factory.CreateClient();

        var response = await client.GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
