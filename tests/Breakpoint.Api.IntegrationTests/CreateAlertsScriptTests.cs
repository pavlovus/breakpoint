using System.Diagnostics;
using System.Text;

namespace Breakpoint.Api.IntegrationTests;

/// <summary>
/// scripts/ops/create-alerts.sh (§16.3, ADR-042) against a fake <c>az</c> that records its arguments: the script only
/// ever runs against Azure by hand, so this is where the commands it forms are checked.
/// </summary>
public sealed class CreateAlertsScriptTests : IDisposable
{
    private const string FakeAz = """
        #!/usr/bin/env bash
        args="$*"
        printf '%s\n---\n' "$args" >> "$AZ_LOG"
        case "$args" in
          "group show"*|"webapp show"*|"resource show"*) echo "/subscriptions/s/resourceGroups/rg-test/fake/$1"; exit 0 ;;
          "monitor action-group show"*)
            if [[ -n "${AZ_EXISTS:-}" ]] || grep -q '^monitor action-group create' "$AZ_LOG"; then echo "/subscriptions/s/ag"; exit 0; fi
            exit 3 ;;
          *" show "*) if [[ -n "${AZ_EXISTS:-}" ]]; then exit 0; fi; exit 3 ;;
        esac
        exit 0
        """;

    private readonly string _bin = Directory.CreateTempSubdirectory("fake-az-").FullName;

    public CreateAlertsScriptTests()
    {
        var az = Path.Combine(_bin, "az");
        File.WriteAllText(az, FakeAz.ReplaceLineEndings("\n"));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(az, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private string Log => Path.Combine(_bin, "az.log");

    public void Dispose() => Directory.Delete(_bin, recursive: true);

    [Fact]
    public async Task Creates_the_action_group_and_every_alert_then_leaves_them_alone()
    {
        var first = await RunAsync(email: "ops@example.invalid");
        var created = await File.ReadAllTextAsync(Log, TestContext.Current.CancellationToken);
        File.Delete(Log);
        var second = await RunAsync(email: "ops@example.invalid", everythingExists: true);
        var again = await File.ReadAllTextAsync(Log, TestContext.Current.CancellationToken);

        Assert.True(first.ExitCode == 0, first.Output);
        Assert.Contains("monitor action-group create -g rg-test -n ag-breakpoint --short-name bp-alerts --action email owner ops@example.invalid", created, StringComparison.Ordinal);
        Assert.Contains("monitor scheduled-query create -g rg-test -n alert-agent-offline --scopes /subscriptions/s/resourceGroups/rg-test/fake/resource", created, StringComparison.Ordinal);
        Assert.Contains("| where earlier > 0 and recent == 0", created, StringComparison.Ordinal);
        Assert.Contains("--evaluation-frequency 5m --window-size 15m", created, StringComparison.Ordinal);
        Assert.Contains("--filter-alert-rule-name Equals alert-agent-offline --schedule-recurrence-type Daily --schedule-recurrence-start-time 22:55:00 --schedule-recurrence-end-time 23:20:00", created, StringComparison.Ordinal);
        Assert.Contains("monitor metrics alert create -g rg-test -n alert-api-5xx --scopes /subscriptions/s/resourceGroups/rg-test/fake/webapp --condition total Http5xx > 5", created, StringComparison.Ordinal);
        Assert.Contains("-n alert-agent-lost", created, StringComparison.Ordinal);
        Assert.Contains("tostring(customDimensions.Reason) == \"AgentLost\"", created, StringComparison.Ordinal);
        Assert.Contains("--action-groups /subscriptions/s/ag", created, StringComparison.Ordinal);
        Assert.DoesNotContain("//", created.Replace("https://", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal); // comments stay in the .kql files

        Assert.True(second.ExitCode == 0, second.Output);
        Assert.DoesNotContain(" create ", again, StringComparison.Ordinal);
        Assert.Contains("= alert-agent-offline exists", second.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refuses_to_start_without_an_address()
    {
        var result = await RunAsync(email: null);

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("ALERT_EMAIL", result.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(Log)); // not a single az call
    }

    private async Task<(int ExitCode, string Output)> RunAsync(string? email, bool everythingExists = false)
    {
        var start = new ProcessStartInfo("bash") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(Path.Combine(RepositoryRoot(), "scripts", "ops", "create-alerts.sh"));
        start.Environment["PATH"] = _bin + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        start.Environment["AZ_LOG"] = Log;
        start.Environment["RESOURCE_GROUP"] = "rg-test";
        start.Environment.Remove("ALERT_EMAIL");
        if (email is not null)
        {
            start.Environment["ALERT_EMAIL"] = email;
        }

        if (everythingExists)
        {
            start.Environment["AZ_EXISTS"] = "1";
        }

        using var process = Process.Start(start)!;
        var output = new StringBuilder();
        process.OutputDataReceived += (_, e) => { lock (output) { output.AppendLine(e.Data); } };
        process.ErrorDataReceived += (_, e) => { lock (output) { output.AppendLine(e.Data); } };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (process.ExitCode, output.ToString());
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Breakpoint.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root (Breakpoint.slnx) not found.");
    }
}
