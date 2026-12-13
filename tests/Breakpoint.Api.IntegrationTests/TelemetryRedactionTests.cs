using System.Diagnostics;
using Breakpoint.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenTelemetry.Instrumentation.AspNetCore;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>A share token in a URL is a working credential: request telemetry must not record it (ADR-041).</summary>
public sealed class TelemetryRedactionTests(SqlServerFixture sql)
{
    [Theory]
    [InlineData("/api/shared/bps_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", "/api/shared/[redacted]")]
    [InlineData("/r/bps_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA", "/r/[redacted]")]
    [InlineData("/R/bps_x", "/R/[redacted]")]
    [InlineData("/api/runs/0193c1a2-0000-7000-8000-000000000000/report", "/api/runs/0193c1a2-0000-7000-8000-000000000000/report")]
    [InlineData("/runs/r1", "/runs/r1")]
    public async Task Request_telemetry_keeps_the_path_but_never_a_share_token(string path, string recorded)
    {
        await using var factory = new ApiFactory(sql.ConnectionString);
        var options = factory.Services.GetRequiredService<IOptionsMonitor<AspNetCoreTraceInstrumentationOptions>>().CurrentValue;
        using var activity = new Activity("request");
        activity.SetTag("url.path", path);
        var context = new DefaultHttpContext();
        context.Request.Path = path;

        options.EnrichWithHttpRequest!(activity, context.Request);

        Assert.Equal(recorded, activity.GetTagItem("url.path"));
    }
}
