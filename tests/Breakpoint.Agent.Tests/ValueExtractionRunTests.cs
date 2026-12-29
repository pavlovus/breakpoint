using Breakpoint.Agent.Tests.Infrastructure;
using Breakpoint.Contracts;
using Breakpoint.Contracts.Agents;
using Breakpoint.Contracts.Scenarios;
using Breakpoint.Engine.Execution;
using Breakpoint.Engine.Safety;

namespace Breakpoint.Agent.Tests;

/// <summary>F-16: values of one response used by later requests, over real HTTP on this machine.</summary>
public sealed class ValueExtractionRunTests : IAsyncLifetime
{
    private static readonly LoadRunner Runner = new(AddressGuard.PublicOrLoopback);
    private TestTargetServer _server = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _server = await TestTargetServer.StartAsync();

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    private async Task<(LoadRunResult Result, CollectingSink Sink)> RunAsync(int virtualUsers, params ScenarioStep[] steps)
    {
        var sink = new CollectingSink();
        var scenario = new ScenarioDefinition { Steps = steps, Stages = [new LoadStage(1, virtualUsers), new LoadStage(1, virtualUsers)] };
        return (await Runner.RunAsync(_server.Origin, scenario, SafetyLimits.Default, sink, Ct), sink);
    }

    private static ScenarioStep Source(string json, params StepExtraction[] extract) => new()
    {
        Name = "source", Method = "POST", Path = "/echo", Body = json, ThinkTimeMs = 50, Extract = extract,
    };

    private static StepExtraction Json(string name, string path) => new(name, ExtractionSource.JsonBody, path);

    [Fact]
    public async Task Values_reach_the_path_headers_and_body_escaped_for_where_they_go()
    {
        var (result, sink) = await RunAsync(
            1,
            Source("""{"id":7,"text":"a/../b?c&d \"q\" é"}""", Json("id", "id"), Json("text", "text"), new("kind", ExtractionSource.Header, "Content-Type")),
            new ScenarioStep
            {
                Name = "use",
                Method = "POST",
                Path = "/items/{{id}}/{{text}}?q={{text}}",
                Headers = [new StepHeader("X-Text", "v={{text}}"), new StepHeader("X-Kind", "{{kind}}")],
                Body = """{"id":{{id}},"text":"{{text}}"}""",
                ThinkTimeMs = 50,
            },
            new ScenarioStep
            {
                Name = "form",
                Method = "POST",
                Path = "/form",
                Headers = [new StepHeader("Content-Type", "application/x-www-form-urlencoded")],
                Body = "text={{text}}",
                ThinkTimeMs = 50,
            });

        Assert.Equal((RunEndReason.Completed, null), (result.Reason, result.Error));
        Assert.Equal(sink.Sum(r => r.Requests), sink.Sum(r => r.Successes));
        const string encoded = "a%2F..%2Fb%3Fc%26d%20%22q%22%20%C3%A9";
        var use = _server.Details.First(r => r.RawTarget.StartsWith("/items", StringComparison.Ordinal));
        Assert.Equal($"/items/7/{encoded}?q={encoded}", use.RawTarget);
        Assert.Equal("v=a/../b?c&d \"q\" é", use.Headers["X-Text"]);
        Assert.Equal("application/json; charset=utf-8", use.Headers["X-Kind"]);
        Assert.Equal("""{"id":7,"text":"a/../b?c&d \"q\" é"}""", use.Body);
        Assert.Equal($"text={encoded}", _server.Details.First(r => r.RawTarget == "/form").Body);
    }

    [Fact]
    public async Task Every_virtual_user_and_iteration_uses_its_own_value()
    {
        await RunAsync(
            5,
            new ScenarioStep { Name = "ticket", Path = "/ticket", ThinkTimeMs = 20, Extract = [Json("ticket", "ticket")] },
            new ScenarioStep { Name = "redeem", Path = "/redeem/{{ticket}}", ThinkTimeMs = 20 });

        var redeemed = _server.Requests.Select(r => r.Path).Where(p => p.StartsWith("/redeem/", StringComparison.Ordinal)).ToArray();
        Assert.True(redeemed.Length > 10, $"only {redeemed.Length} redeemed");
        Assert.Equal(redeemed.Length, redeemed.Distinct().Count());
    }

    [Theory]
    [InlineData("""{"other":1}""")]
    [InlineData("""{"token":""}""")]
    [InlineData("""{"token":null}""")]
    [InlineData("""{"token":"a\r\nHost: evil"}""")]
    [InlineData("""{"token":"\ud800"}""")]
    [InlineData("not json")]
    public async Task Without_a_usable_value_the_request_is_an_error_and_later_steps_are_not_sent(string body)
    {
        var (result, sink) = await RunAsync(
            1, Source(body, Json("token", "token")), new ScenarioStep { Name = "use", Path = "/use/{{token}}", ThinkTimeMs = 50 });

        Assert.Equal(RunEndReason.Completed, result.Reason);
        Assert.True(sink.Sum(r => r.Requests) > 3);
        Assert.Equal(sink.Sum(r => r.Requests), sink.Sum(r => r.ExtractionErrors));
        Assert.Equal(sink.Sum(r => r.Requests), (int)sink.MergedHistogram().TotalCount);
        Assert.DoesNotContain(_server.Requests, r => r.Path.StartsWith("/use", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_failed_request_keeps_its_own_outcome_and_also_ends_the_iteration()
    {
        var (_, sink) = await RunAsync(
            1,
            new ScenarioStep { Name = "login", Path = "/status/401", ThinkTimeMs = 50, Extract = [Json("token", "token")] },
            new ScenarioStep { Name = "use", Path = "/use/{{token}}", ThinkTimeMs = 50 });

        Assert.True(sink.Sum(r => r.HttpErrors) > 3);
        Assert.Equal(sink.Sum(r => r.Requests), sink.Sum(r => r.HttpErrors));
        Assert.DoesNotContain(_server.Requests, r => r.Path.StartsWith("/use", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Values_that_blow_up_the_url_stop_the_run()
    {
        var value = new string('é', 3_000);
        var (result, _) = await RunAsync(
            1, Source($$"""{"v":"{{value}}"}""", Json("v", "v")), new ScenarioStep { Name = "use", Path = "/use/{{v}}" });

        Assert.Equal(RunEndReason.Failed, result.Reason);
        Assert.Contains("URL of step 'use' became longer", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("é", result.Error, StringComparison.Ordinal);
    }
}
