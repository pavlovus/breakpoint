using Breakpoint.Contracts;
using Breakpoint.Contracts.Scenarios;
using Breakpoint.Engine.Scenarios;

namespace Breakpoint.Engine.Tests.Scenarios;

public sealed class ScenarioValidatorTests
{
    private static readonly ScenarioDefinition Valid = new()
    {
        Steps =
        [
            new ScenarioStep { Name = "List", Method = "GET", Path = "/api/products?page=2" },
            new ScenarioStep
            {
                Name = "Order",
                Method = "POST",
                Path = "/api/orders",
                Headers = [new StepHeader("Content-Type", "application/json"), new StepHeader("X-Api-Key", "k")],
                Body = """{"lines":[{"productId":1,"quantity":2}]}""",
                ExpectedStatus = 201,
                ThinkTimeMs = 500,
            },
        ],
        Stages = [new LoadStage(60, 50), new LoadStage(120, 50), new LoadStage(30, 0)],
        RequestTimeoutSeconds = 10,
        Thresholds = new ScenarioThresholds { P95LatencyMs = 500, MaxErrorRatePercent = 1 },
    };

    private static IReadOnlyDictionary<string, string[]> Validate(ScenarioDefinition definition) =>
        ScenarioValidator.Validate(definition, SafetyLimits.Default);

    private static ScenarioDefinition WithStep(ScenarioStep step) => Valid with { Steps = [step] };

    [Fact]
    public void A_valid_scenario_has_no_errors() => Assert.Empty(Validate(Valid));

    [Fact]
    public void Totals_are_derived_from_the_stages()
    {
        Assert.Equal(210, Valid.TotalDurationSeconds);
        Assert.Equal(50, Valid.PeakVirtualUsers);
    }

    [Theory]
    [InlineData("api/products")]              // relative without slash
    [InlineData("https://evil.example/")]     // absolute URL
    [InlineData("//evil.example/x")]          // scheme-relative
    [InlineData("/\\evil.example")]           // backslash trick
    [InlineData("/a b")]                      // raw space
    [InlineData("/a\r\nHost: evil")]          // header injection attempt
    [InlineData("/page#top")]
    [InlineData("")]
    public void Paths_that_could_leave_the_origin_or_break_the_request_are_rejected(string path) =>
        Assert.Contains("steps[0].path", Validate(WithStep(new ScenarioStep { Name = "x", Path = path })).Keys);

    [Theory]
    [InlineData("/")]
    [InlineData("/api/products/search?q=Model%2042")]
    [InlineData("/redirect?to=https://example.com")] // a URL in the query is just data
    [InlineData("/@evil.example")]                   // still a path on the origin
    public void Ordinary_paths_are_accepted(string path) =>
        Assert.Empty(Validate(WithStep(new ScenarioStep { Name = "x", Path = path })));

    [Theory]
    [InlineData("Host")]
    [InlineData("host")]
    [InlineData("Content-Length")]
    [InlineData("Connection")]
    [InlineData("Transfer-Encoding")]
    [InlineData("Bad Header")]
    [InlineData("X-Evil:")]
    public void Forbidden_or_malformed_header_names_are_rejected(string name) =>
        Assert.Contains(
            "steps[0].headers[0].name",
            Validate(WithStep(new ScenarioStep { Name = "x", Path = "/", Headers = [new StepHeader(name, "v")] })).Keys);

    [Fact]
    public void Header_values_with_line_breaks_are_rejected() =>
        Assert.Contains(
            "steps[0].headers[0].value",
            Validate(WithStep(new ScenarioStep { Name = "x", Path = "/", Headers = [new StepHeader("X-A", "a\r\nHost: evil")] })).Keys);

    [Fact]
    public void Duplicate_header_names_are_rejected_case_insensitively() =>
        Assert.Contains(
            "steps[0].headers[1].name",
            Validate(WithStep(new ScenarioStep { Name = "x", Path = "/", Headers = [new StepHeader("X-A", "1"), new StepHeader("x-a", "2")] })).Keys);

    [Fact]
    public void More_than_ten_headers_are_rejected()
    {
        var headers = Enumerable.Range(0, 11).Select(i => new StepHeader($"X-{i}", "v")).ToList();
        Assert.Contains("steps[0].headers", Validate(WithStep(new ScenarioStep { Name = "x", Path = "/", Headers = headers })).Keys);
    }

    [Fact]
    public void Body_over_16_KB_is_rejected() =>
        Assert.Contains(
            "steps[0].body",
            Validate(WithStep(new ScenarioStep { Name = "x", Method = "POST", Path = "/", Body = new string('a', 16 * 1024 + 1) })).Keys);

    [Theory]
    [InlineData("get")]
    [InlineData("HEAD")]
    [InlineData("CONNECT")]
    [InlineData("TRACE")]
    public void Only_the_five_supported_methods_are_accepted(string method) =>
        Assert.Contains("steps[0].method", Validate(WithStep(new ScenarioStep { Name = "x", Method = method, Path = "/" })).Keys);

    [Theory]
    [InlineData(-1)]
    [InlineData(10_001)]
    public void Think_time_must_be_within_0_and_10_seconds(int thinkTimeMs) =>
        Assert.Contains("steps[0].thinkTimeMs", Validate(WithStep(new ScenarioStep { Name = "x", Path = "/", ThinkTimeMs = thinkTimeMs })).Keys);

    [Fact]
    public void Step_count_must_be_1_to_10()
    {
        var eleven = Enumerable.Range(0, 11).Select(i => new ScenarioStep { Name = $"s{i}", Path = "/" }).ToList();
        Assert.Contains("steps", Validate(Valid with { Steps = [] }).Keys);
        Assert.Contains("steps", Validate(Valid with { Steps = eleven }).Keys);
    }

    [Fact]
    public void Virtual_users_above_the_cap_are_rejected() =>
        Assert.Contains("stages[0].targetVirtualUsers", Validate(Valid with { Stages = [new LoadStage(60, 201)] }).Keys);

    [Fact]
    public void Exactly_the_caps_are_allowed() =>
        Assert.Empty(Validate(Valid with { Stages = [new LoadStage(300, 200), new LoadStage(300, 200)] }));

    [Fact]
    public void Total_duration_above_600_seconds_is_rejected()
    {
        var errors = Validate(Valid with { Stages = [new LoadStage(300, 10), new LoadStage(301, 10)] });
        Assert.Contains(errors["stages"], e => e.Contains("601", StringComparison.Ordinal));
    }

    [Fact]
    public void Caps_come_from_the_limits_not_from_constants()
    {
        var strict = new SafetyLimits { MaxVirtualUsers = 10, MaxDurationSeconds = 60 };
        var errors = ScenarioValidator.Validate(Valid, strict);
        Assert.Contains("stages[0].targetVirtualUsers", errors.Keys);
        Assert.Contains("stages", errors.Keys);
    }

    [Fact]
    public void A_profile_without_any_virtual_user_is_rejected() =>
        Assert.Contains("stages", Validate(Valid with { Stages = [new LoadStage(60, 0)] }).Keys);

    [Theory]
    [InlineData(0)]
    [InlineData(31)]
    public void Request_timeout_must_be_1_to_30_seconds(int seconds) =>
        Assert.Contains("requestTimeoutSeconds", Validate(Valid with { RequestTimeoutSeconds = seconds }).Keys);

    [Fact]
    public void Threshold_values_must_be_sensible()
    {
        var errors = Validate(Valid with
        {
            Thresholds = new ScenarioThresholds { P95LatencyMs = 0, P99LatencyMs = double.NaN, MaxErrorRatePercent = 101 },
        });
        Assert.Contains("thresholds.p95LatencyMs", errors.Keys);
        Assert.Contains("thresholds.p99LatencyMs", errors.Keys);
        Assert.Contains("thresholds.maxErrorRatePercent", errors.Keys);
    }

    [Fact]
    public void Null_collections_from_bad_json_are_errors_not_crashes()
    {
        var errors = Validate(new ScenarioDefinition { Steps = null!, Stages = null! });
        Assert.Contains("steps", errors.Keys);
        Assert.Contains("stages", errors.Keys);
    }
}
