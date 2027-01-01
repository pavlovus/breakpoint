using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Slowshop.Api.IntegrationTests.Infrastructure;

public sealed class SlowshopFactory(string connectionString, bool regression = false, string? verificationToken = null, string? appInsights = null)
    : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Default", connectionString);
        builder.UseSetting("Demo:Regression", regression.ToString());
        builder.UseSetting("Verification:Token", verificationToken ?? string.Empty);
        builder.UseSetting("APPLICATIONINSIGHTS_CONNECTION_STRING", appInsights ?? string.Empty);
    }
}
