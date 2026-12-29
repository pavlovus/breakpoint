using System.Net;
using System.Net.NetworkInformation;
using Microsoft.Extensions.Options;

namespace Breakpoint.Agent;

/// <summary>
/// The pull loop (FR-06 AC1, ADR-020): ask for work (the server long-polls up to 20 s), run it, ask again.
/// One run at a time (FR-12 AC1). No inbound ports: everything is an outbound HTTPS call.
/// </summary>
public sealed partial class AgentWorker(
    ControlPlaneClient controlPlane, RunExecutor executor, TimeProvider time, ILogger<AgentWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogStarted(AgentVersion.Current);
        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var job = await controlPlane.NextJobAsync(stoppingToken);
                failures = 0;
                if (job is not null)
                {
                    await executor.ExecuteAsync(job, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                failures++;
                var delay = Backoff(failures);
                if (ex is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized })
                {
                    LogUnauthorized(delay.TotalSeconds);
                }
                else
                {
                    LogPollFailed(ex.Message, delay.TotalSeconds);
                }

                try
                {
                    await Task.Delay(delay, time, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    /// <summary>1, 2, 4, ... 30 s: a control plane outage doesn't turn into a flood of requests.</summary>
    public static TimeSpan Backoff(int failures) => TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, Math.Min(failures - 1, 5))));

    [LoggerMessage(Level = LogLevel.Information, Message = "Breakpoint agent {Version} started; polling for work")]
    private partial void LogStarted(string version);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Polling for work failed ({Error}); next attempt in {Seconds} s")]
    private partial void LogPollFailed(string error, double seconds);

    [LoggerMessage(Level = LogLevel.Error, Message = "The control plane refused this agent's key (disabled or rotated?); next attempt in {Seconds} s")]
    private partial void LogUnauthorized(double seconds);
}

/// <summary>FR-11 AC3: every ~10 s, version, CPU, memory, open sockets and the current run.</summary>
public sealed partial class HeartbeatService(
    ControlPlaneClient controlPlane, AgentStatus status, AgentTelemetry telemetry, IOptions<AgentOptions> options, TimeProvider time,
    ILogger<HeartbeatService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var cpu = new CpuSampler();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.HeartbeatIntervalSeconds), time);
        do
        {
            try
            {
                var heartbeat = new Contracts.Agents.HeartbeatRequest(
                    AgentVersion.Current, Math.Round(cpu.Sample(), 1), CpuSampler.WorkingSetMegabytes(), OpenTcpConnections(), status.CurrentRunId);
                telemetry.Heartbeat(heartbeat);
                await controlPlane.HeartbeatAsync(heartbeat, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                LogHeartbeatFailed(ex.Message);
            }
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Machine-wide TCP connections: on a dedicated load VM these are the agent's (troubleshooting: <c>ss -s</c>).</summary>
    private static int OpenTcpConnections()
    {
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections().Length;
        }
        catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException)
        {
            return -1;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Heartbeat failed: {Error}")]
    private partial void LogHeartbeatFailed(string error);
}
