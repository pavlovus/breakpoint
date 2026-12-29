using Breakpoint.Agent.Tests.Infrastructure;
using Breakpoint.Contracts;
using Breakpoint.Contracts.Agents;
using Breakpoint.Contracts.Scenarios;
using Breakpoint.Engine.Execution;
using Breakpoint.Engine.Safety;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Breakpoint.Agent.Tests;

/// <summary>The HTTP/2 option (§9.2, ADR-059) against a real local HTTPS server.</summary>
public sealed class Http2Tests
{
    private const int Users = 20;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static LoadRunner Runner(AddressGuard guard) => new(guard) { CertificateValidation = (_, _, _, _) => true };

    /// <summary>100 ms keeps all users busy at once: 20 / 0.1 s stays below the requests/s cap.</summary>
    private static ScenarioDefinition Scenario(bool http2, string path = "/delay/100") => new()
    {
        Steps = [new ScenarioStep { Name = "step", Path = path }],
        Stages = [new LoadStage(1, Users), new LoadStage(1, Users)],
        Http2 = http2,
    };

    private static Task<LoadRunResult> RunAsync(TestTargetServer server, ScenarioDefinition scenario, CollectingSink sink) =>
        Runner(AddressGuard.PublicOrLoopback).RunAsync(server.Origin, scenario, SafetyLimits.Default, sink, Ct);

    [Fact]
    public async Task Virtual_users_share_a_connection_over_http2()
    {
        await using var server = await TestTargetServer.StartAsync(HttpProtocols.Http1AndHttp2);
        var sink = new CollectingSink();

        var result = await RunAsync(server, Scenario(http2: true), sink);

        Assert.Equal((RunEndReason.Completed, null), (result.Reason, result.Error));
        Assert.True(sink.Sum(r => r.Successes) > 100, $"only {sink.Sum(r => r.Successes)} requests");
        Assert.Equal(sink.Sum(r => r.Requests), sink.Sum(r => r.Successes));
        Assert.All(server.Connections.Values, protocol => Assert.Equal("HTTP/2", protocol));
        Assert.True(server.Connections.Count < Users / 2, $"{server.Connections.Count} connections");
        // Measured like over HTTP/1.1: 100 ms of the server plus little else.
        Assert.InRange(sink.MergedHistogram().ValueAtPercentile(50), 100_000, 115_000);
    }

    [Fact]
    public async Task Http1_stays_the_default_even_when_the_target_offers_http2()
    {
        await using var server = await TestTargetServer.StartAsync(HttpProtocols.Http1AndHttp2);

        var result = await RunAsync(server, Scenario(http2: false), new CollectingSink());

        Assert.Equal(RunEndReason.Completed, result.Reason);
        Assert.All(server.Connections.Values, protocol => Assert.Equal("HTTP/1.1", protocol));
        Assert.True(server.Connections.Count >= Users, $"{server.Connections.Count} connections");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_target_without_http2_stops_the_run_and_is_named(bool https)
    {
        await using var server = await TestTargetServer.StartAsync(https ? HttpProtocols.Http1 : null);
        var sink = new CollectingSink();

        var result = await RunAsync(server, Scenario(http2: true), sink);

        Assert.Equal(RunEndReason.Failed, result.Reason);
        Assert.Contains("answered over HTTP/1.1 although the scenario asks for HTTP/2", result.Error, StringComparison.Ordinal);
        Assert.Equal(0, sink.Sum(r => r.Requests));
        Assert.True(server.Requests.Count <= Users, $"{server.Requests.Count} requests");
    }

    [Fact]
    public async Task A_body_over_the_cap_is_cut_over_http2_too()
    {
        await using var server = await TestTargetServer.StartAsync(HttpProtocols.Http1AndHttp2);
        var sink = new CollectingSink();

        var result = await RunAsync(server, Scenario(http2: true, "/big/3000000"), sink);

        Assert.Equal(RunEndReason.Completed, result.Reason);
        Assert.True(sink.Sum(r => r.BodyTooLarge) > 0);
        Assert.Equal(sink.Sum(r => r.Requests), sink.Sum(r => r.BodyTooLarge));
    }

    [Fact]
    public async Task The_address_guard_covers_http2_connections()
    {
        await using var server = await TestTargetServer.StartAsync(HttpProtocols.Http1AndHttp2);

        var result = await Runner(AddressGuard.PublicOnly).RunAsync(server.Origin, Scenario(http2: true), SafetyLimits.Default, new CollectingSink(), Ct);

        Assert.Equal(RunEndReason.Failed, result.Reason);
        Assert.Contains("127.0.0.1", result.Error, StringComparison.Ordinal);
        Assert.Empty(server.Requests);
    }
}
