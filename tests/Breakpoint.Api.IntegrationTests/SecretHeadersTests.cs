using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Breakpoint.Api.IntegrationTests.Infrastructure;
using Breakpoint.Contracts.Agents;
using Breakpoint.Contracts.Scenarios;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>FR-04 AC5 / F-18: a secret header reaches the target and nobody else.</summary>
[Collection(RunHarness.Collection)]
public sealed class SecretHeadersTests(SqlServerFixture sql)
{
    private const string Secret = "Bearer s3cret-value-1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static object Body(Guid targetId, object[] headers, int version = 0) => new
    {
        name = "With auth",
        targetId,
        version,
        definition = new
        {
            steps = new object[] { new { name = "List", method = "GET", path = "/api/products", headers } },
            stages = new object[] { new { durationSeconds = 10, targetVirtualUsers = 1 } },
        },
    };

    private static object SecretHeader(string value, Guid? secretId = null, string name = "Authorization") =>
        new { name, value, isSecret = true, secretId };

    private static async Task<(ScenarioDto Scenario, string Json)> ReadAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var json = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(expected == response.StatusCode, json);
        return (JsonSerializer.Deserialize<ScenarioDto>(json, RunHarness.Json)!, json);
    }

    private static async Task<ScenarioDto> CreateAsync(RunHarness h)
    {
        var response = await h.User.PostAsJsonAsync($"/api/projects/{h.ProjectId}/scenarios", Body(h.TargetId, [SecretHeader(Secret)]), Ct);
        return (await ReadAsync(response, HttpStatusCode.Created)).Scenario;
    }

    private static StepHeader Header(ScenarioDto scenario) => Assert.Single(Assert.Single(scenario.Definition.Steps).Headers);

    private static async Task<string> SentToAgentAsync(RunHarness h, Guid scenarioId)
    {
        var agent = await h.RegisterAgentAsync();
        await h.StartRunAsync(scenarioId);
        var job = (await agent.NextJobAsync())!;
        (await agent.StartedAsync(job.RunId)).EnsureSuccessStatusCode();
        (await agent.FinishedAsync(job.RunId, RunEndReason.Completed)).EnsureSuccessStatusCode();
        return Assert.Single(Assert.Single(job.Scenario.Steps).Headers).Value;
    }

    [Fact]
    public async Task A_secret_is_encrypted_at_rest_hidden_from_every_answer_and_plain_only_for_the_agent()
    {
        await using var h = await RunHarness.StartAsync(sql);

        var created = await ReadAsync(
            await h.User.PostAsJsonAsync($"/api/projects/{h.ProjectId}/scenarios", Body(h.TargetId, [SecretHeader(Secret)]), Ct), HttpStatusCode.Created);
        var id = created.Scenario.Id;
        var read = await h.User.GetStringAsync($"/api/scenarios/{id}", Ct);
        var agent = await h.RegisterAgentAsync();
        var run = await h.StartRunAsync(id);
        var job = await agent.NextJobAsync();
        (await agent.StartedAsync(run.Id)).EnsureSuccessStatusCode();
        (await agent.FinishedAsync(run.Id, RunEndReason.Completed)).EnsureSuccessStatusCode();
        var runScenario = await h.User.GetStringAsync($"/api/runs/{run.Id}/scenario", Ct);
        var share = await (await h.User.PostAsync($"/api/runs/{run.Id}/share", null, Ct)).Content.ReadFromJsonAsync<ShareDto>(Ct);
        using var anonymous = h.Factory.CreateClient();
        var shared = await anonymous.GetStringAsync($"/api/shared/{share!.Token}", Ct);
        var (stored, snapshot) = await h.WithDbAsync(async db => (
            await db.Scenarios.IgnoreQueryFilters().Where(s => s.Id == id).Select(s => s.Definition).SingleAsync(Ct),
            await db.Runs.IgnoreQueryFilters().Where(r => r.Id == run.Id).Select(r => r.ScenarioSnapshot).SingleAsync(Ct)));

        Assert.Equal(Secret, Assert.Single(Assert.Single(job!.Scenario.Steps).Headers).Value);
        foreach (var text in new[] { created.Json, read, runScenario, shared, stored, snapshot })
        {
            Assert.DoesNotContain("s3cret", text, StringComparison.Ordinal);
        }

        // The ciphertext stays in the database, too.
        var ciphertext = Header(JsonSerializer.Deserialize<ScenarioDto>($$"""{"definition":{{stored}}}""", RunHarness.Json)!).Value;
        Assert.NotEmpty(ciphertext);
        Assert.DoesNotContain(ciphertext, read, StringComparison.Ordinal);
        Assert.DoesNotContain(ciphertext, runScenario, StringComparison.Ordinal);
        Assert.DoesNotContain(h.Logs.Entries, e => e.Message.Contains("s3cret", StringComparison.Ordinal));
        var header = Header(created.Scenario);
        Assert.Equal(("Authorization", string.Empty, true), (header.Name, header.Value, header.IsSecret));
        Assert.NotNull(header.SecretId);
    }

    [Fact]
    public async Task Saving_without_a_value_keeps_the_secret_even_when_its_step_moved()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var scenario = await CreateAsync(h);
        var secretId = Header(scenario).SecretId;

        // Another header in front of it: position must not matter.
        var saved = await ReadAsync(
            await h.User.PutAsJsonAsync(
                $"/api/scenarios/{scenario.Id}",
                Body(h.TargetId, [new { name = "X-First", value = "1" }, SecretHeader(string.Empty, secretId)], version: 1), Ct),
            HttpStatusCode.OK);
        var agent = await h.RegisterAgentAsync();
        await h.StartRunAsync(scenario.Id);
        var job = await agent.NextJobAsync();

        Assert.Equal(secretId, Assert.Single(saved.Scenario.Definition.Steps).Headers[1].SecretId);
        Assert.Equal(["1", Secret], Assert.Single(job!.Scenario.Steps).Headers.Select(x => x.Value));
    }

    [Fact]
    public async Task A_new_value_replaces_the_secret_and_retires_its_id()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var scenario = await CreateAsync(h);
        var oldId = Header(scenario).SecretId;

        var saved = await ReadAsync(
            await h.User.PutAsJsonAsync($"/api/scenarios/{scenario.Id}", Body(h.TargetId, [SecretHeader("Bearer new", oldId)], version: 1), Ct),
            HttpStatusCode.OK);
        var stale = await h.User.PutAsJsonAsync($"/api/scenarios/{scenario.Id}", Body(h.TargetId, [SecretHeader(string.Empty, oldId)], version: 2), Ct);

        Assert.NotEqual(oldId, Header(saved.Scenario).SecretId);
        Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode);
        Assert.Equal("Bearer new", await SentToAgentAsync(h, scenario.Id));
    }

    [Fact]
    public async Task Turning_a_secret_into_a_normal_header_never_reveals_it()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var scenario = await CreateAsync(h);

        var saved = await ReadAsync(
            await h.User.PutAsJsonAsync(
                $"/api/scenarios/{scenario.Id}",
                Body(h.TargetId, [new { name = "Authorization", value = "", isSecret = false, secretId = Header(scenario).SecretId }], version: 1), Ct),
            HttpStatusCode.OK);

        Assert.Equal((string.Empty, false, null), (Header(saved.Scenario).Value, Header(saved.Scenario).IsSecret, Header(saved.Scenario).SecretId));
        Assert.Equal(string.Empty, await SentToAgentAsync(h, scenario.Id));
    }

    [Fact]
    public async Task A_stored_secret_cannot_follow_the_scenario_to_another_target_or_scenario()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var scenario = await CreateAsync(h);
        var secretId = Header(scenario).SecretId;
        var otherTarget = await TargetsTests.CreateTargetAsync(h.User, h.ProjectId, "https://other.example.com");

        var moved = await h.User.PutAsJsonAsync(
            $"/api/scenarios/{scenario.Id}", Body(otherTarget.Id, [SecretHeader(string.Empty, secretId)], version: 1), Ct);
        var copied = await h.User.PostAsJsonAsync(
            $"/api/projects/{h.ProjectId}/scenarios", Body(otherTarget.Id, [SecretHeader(string.Empty, secretId)]), Ct);
        var reentered = await h.User.PutAsJsonAsync(
            $"/api/scenarios/{scenario.Id}", Body(otherTarget.Id, [SecretHeader("Bearer other", secretId)], version: 1), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, moved.StatusCode);
        Assert.Contains("definition.steps[0].headers[0].value", await moved.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, copied.StatusCode);
        Assert.Equal(HttpStatusCode.OK, reentered.StatusCode);
    }

    [Fact]
    public async Task The_rules_for_header_values_apply_to_secrets_and_the_error_does_not_quote_them()
    {
        await using var h = await RunHarness.StartAsync(sql);

        var injected = await h.User.PostAsJsonAsync(
            $"/api/projects/{h.ProjectId}/scenarios", Body(h.TargetId, [SecretHeader("s3cret\r\nHost: evil")]), Ct);
        var longest = await h.User.PostAsJsonAsync(
            $"/api/projects/{h.ProjectId}/scenarios", Body(h.TargetId, [SecretHeader(new string('x', 4096))]), Ct);
        var created = await ReadAsync(longest, HttpStatusCode.Created);

        Assert.Equal(HttpStatusCode.BadRequest, injected.StatusCode);
        Assert.DoesNotContain("s3cret", await injected.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        // The ciphertext is longer than the limit for a value: a run must still start.
        Assert.Equal(4096, (await SentToAgentAsync(h, created.Scenario.Id)).Length);
    }

    [Fact]
    public async Task With_a_lost_key_ring_the_start_is_refused_and_a_queued_run_fails_without_blocking_the_next()
    {
        await using var h = await RunHarness.StartAsync(sql);
        var scenario = await CreateAsync(h);
        var doomed = await h.StartRunAsync(scenario.Id);
        // The test clock stands still: with equal times the queue order of the two runs would be random.
        h.Clock.Advance(TimeSpan.FromSeconds(1));
        var healthy = await h.StartRunAsync();
        var foreign = new EphemeralDataProtectionProvider().CreateProtector("other").Protect(Secret);
        await h.WithDbAsync(async db =>
        {
            var stored = await db.Scenarios.IgnoreQueryFilters().SingleAsync(s => s.Id == scenario.Id, Ct);
            var ciphertext = Header(JsonSerializer.Deserialize<ScenarioDto>($$"""{"definition":{{stored.Definition}}}""", RunHarness.Json)!).Value;
            stored.Definition = stored.Definition.Replace(ciphertext, foreign, StringComparison.Ordinal);
            await db.SaveChangesAsync(Ct);
            return await db.Runs.IgnoreQueryFilters().Where(r => r.Id == doomed.Id)
                .ExecuteUpdateAsync(r => r.SetProperty(x => x.ScenarioSnapshot, stored.Definition), Ct);
        });

        var start = await h.StartRunResponseAsync(scenario.Id);
        var agent = await h.RegisterAgentAsync();
        var job = await agent.NextJobAsync();
        var failed = await h.GetRunAsync(doomed.Id);

        Assert.Equal(HttpStatusCode.Conflict, start.StatusCode);
        Assert.Contains("can no longer be decrypted", await start.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(healthy.Id, job?.RunId);
        Assert.Equal(("Failed", "AgentError"), (failed.Status, failed.FailureReason));
    }

    [Fact]
    public void A_header_formatted_into_a_message_hides_its_secret()
    {
        Assert.Equal("Authorization: [secret]", new StepHeader("Authorization", Secret, IsSecret: true).ToString());
        Assert.Equal("Accept: text/html", new StepHeader("Accept", "text/html").ToString());
    }

    private sealed record ScenarioDto(Guid Id, int Version, ScenarioDefinition Definition);

    private sealed record ShareDto(string Token);
}
