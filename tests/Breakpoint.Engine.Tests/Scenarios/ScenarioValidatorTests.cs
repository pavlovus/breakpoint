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
    public void Limits_of_a_step_follow_the_same_rules_under_the_steps_key()
    {
        var step = Valid.Steps[0] with { Thresholds = new ScenarioThresholds { P95LatencyMs = 60_001, P99LatencyMs = 100, MaxErrorRatePercent = -1 } };

        Assert.Equal(["steps[0].thresholds.p95LatencyMs", "steps[0].thresholds.maxErrorRatePercent"], Validate(WithStep(step)).Keys);
    }

    private static ScenarioDefinition LoginThen(ScenarioStep next, params StepExtraction[] extract) => Valid with
    {
        Steps = [new ScenarioStep { Name = "Login", Method = "POST", Path = "/login", Extract = extract }, next],
    };

    private static readonly StepExtraction Token = new("token", ExtractionSource.JsonBody, "data.token");

    [Fact]
    public void Values_of_an_earlier_step_can_be_used_in_path_headers_and_body() =>
        Assert.Empty(Validate(LoginThen(
            new ScenarioStep
            {
                Name = "Use",
                Method = "POST",
                Path = "/users/{{ID}}?t={{ token }}",
                Headers = [new StepHeader("Authorization", "Bearer {{token}}")],
                Body = """{"a":{"id":"{{ID}}"}}""",
            },
            Token,
            new StepExtraction("ID", ExtractionSource.Header, "X-Id"))));

    [Fact]
    public void Values_that_no_earlier_step_extracts_are_rejected_without_quoting_a_header()
    {
        // The step's own value does not exist yet when it is sent.
        var errors = Validate(WithStep(new ScenarioStep
        {
            Name = "x",
            Path = "/{{token}}",
            Headers = [new StepHeader("X-Key", "s3cret{{typo}}", IsSecret: true)],
            Body = "{{missing}}",
            Extract = [Token],
        }));

        Assert.Equal(["steps[0].body", "steps[0].headers[0].value", "steps[0].path"], errors.Keys.Order());
        Assert.Contains("{{token}}", errors["steps[0].path"][0], StringComparison.Ordinal);
        Assert.DoesNotContain("typo", errors["steps[0].headers[0].value"][0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("//evil.example/{{token}}")]
    [InlineData("{{token}}")]
    [InlineData("/{{token}} b")]
    public void A_path_with_values_must_still_stay_on_the_origin(string path) =>
        Assert.Contains("steps[1].path", Validate(LoginThen(new ScenarioStep { Name = "x", Path = path }, Token)).Keys);

    [Theory]
    [InlineData("1st", ExtractionSource.JsonBody, "a", "name")]
    [InlineData("a-b", ExtractionSource.JsonBody, "a", "name")]
    [InlineData("a\n", ExtractionSource.JsonBody, "a", "name")]
    [InlineData("a", ExtractionSource.JsonBody, "", "expression")]
    [InlineData("a", ExtractionSource.JsonBody, "items[x]", "expression")]
    [InlineData("a", ExtractionSource.Header, "Bad Header", "expression")]
    [InlineData("a", ExtractionSource.Header, "", "expression")]
    [InlineData("a", (ExtractionSource)7, "x", "source")]
    public void Malformed_extractions_are_rejected(string name, ExtractionSource source, string expression, string field) =>
        Assert.Equal(
            [$"steps[0].extract[0].{field}"],
            Validate(WithStep(new ScenarioStep { Name = "x", Path = "/", Extract = [new StepExtraction(name, source, expression)] })).Keys);

    [Fact]
    public void Extractions_and_placeholders_are_limited_and_null_safe()
    {
        var six = Enumerable.Range(0, 6).Select(i => new StepExtraction($"v{i}", ExtractionSource.JsonBody, "a")).ToArray();
        Assert.Contains("steps[0].extract", Validate(WithStep(new ScenarioStep { Name = "x", Path = "/", Extract = six })).Keys);
        Assert.Contains("steps[0].extract[1].name", Validate(WithStep(new ScenarioStep { Name = "x", Path = "/", Extract = [Token, Token] })).Keys);
        Assert.Contains("steps[0].extract[0].name", Validate(WithStep(new ScenarioStep { Name = "x", Path = "/", Extract = [null!] })).Keys);
        Assert.Contains("steps[0].extract[0].expression", Validate(WithStep(new ScenarioStep { Name = "x", Path = "/", Extract = [Token with { Expression = null! }] })).Keys);
        Assert.Empty(Validate(WithStep(new ScenarioStep { Name = "x", Path = "/", Extract = null!, Headers = null! })));
        var many = string.Concat(Enumerable.Repeat("{{token}}", ScenarioValidator.MaxPlaceholders + 1));
        Assert.Contains("steps[1].path", Validate(LoginThen(new ScenarioStep { Name = "x", Path = "/" + many }, Token)).Keys);
    }

    [Fact]
    public void Header_name_with_a_trailing_line_break_is_rejected() =>
        Assert.Contains("steps[0].headers[0].name", Validate(WithStep(new ScenarioStep { Name = "x", Path = "/", Headers = [new StepHeader("X-A\n", "v")] })).Keys);

    [Fact]
    public void Null_collections_from_bad_json_are_errors_not_crashes()
    {
        var errors = Validate(new ScenarioDefinition { Steps = null!, Stages = null! });
        Assert.Contains("steps", errors.Keys);
        Assert.Contains("stages", errors.Keys);
    }

    private static ScenarioDefinition Open(int arrivalsPerSecond, int thinkTimeMs = 0) => Valid with
    {
        LoadModel = LoadModel.Open,
        Steps = [Valid.Steps[0] with { ThinkTimeMs = thinkTimeMs }, Valid.Steps[1] with { ThinkTimeMs = 10_000 }],
        Stages = [new LoadStage(60, 0, arrivalsPerSecond)],
    };

    [Fact]
    public void An_open_scenario_is_limited_by_requests_per_second_over_all_steps()
    {
        Assert.Empty(Validate(Open(150))); // × 2 steps = the cap; the pause after the last step doesn't count
        Assert.Contains("stages[0].targetArrivalsPerSecond", Validate(Open(151)).Keys);
        Assert.Contains("stages[0].targetArrivalsPerSecond", Validate(Open(-1)).Keys);
        Assert.Contains("stages", Validate(Open(0)).Keys);
        Assert.Equal((0, 150), (Open(150).PeakVirtualUsers, Open(150).PeakArrivalsPerSecond));
        Assert.Null(Valid.PeakArrivalsPerSecond);
    }

    [Fact]
    public void An_open_scenario_whose_users_think_too_long_for_the_cap_is_rejected()
    {
        Assert.Empty(Validate(Open(39, thinkTimeMs: 5_000)));
        Assert.Contains("stages", Validate(Open(40, thinkTimeMs: 5_000)).Keys); // 40/s × 5 s = all 200 users, only thinking
    }

    [Fact]
    public void An_unknown_load_model_is_rejected() => Assert.Contains("loadModel", Validate(Valid with { LoadModel = (LoadModel)5 }).Keys);
}
