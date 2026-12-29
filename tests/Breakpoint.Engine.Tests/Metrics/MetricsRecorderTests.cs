using Breakpoint.Engine.Metrics;

namespace Breakpoint.Engine.Tests.Metrics;

public sealed class MetricsRecorderTests
{
    [Fact]
    public void A_second_reports_counts_status_codes_and_latency_per_step()
    {
        var recorder = new MetricsRecorder(stepCount: 2);
        recorder.Record(0, RequestOutcome.Success, 200, 10_000);
        recorder.Record(0, RequestOutcome.Success, 200, 20_000);
        recorder.Record(0, RequestOutcome.HttpError, 503, 5_000);
        recorder.Record(1, RequestOutcome.Timeout, 0, 10_000_000);
        recorder.Record(1, RequestOutcome.ConnectionError, 0, 0);
        recorder.Record(1, RequestOutcome.BodyTooLarge, 200, 300_000);
        recorder.Record(1, RequestOutcome.Cancelled, 0, 1);

        var rows = recorder.Flush(second: 7, activeVirtualUsers: 12);

        var first = rows[0];
        Assert.Equal((7, 0, 12), (first.Second, first.StepIndex, first.ActiveVirtualUsers));
        Assert.Equal((3, 2, 1, 0, 0, 0), (first.Requests, first.Successes, first.HttpErrors, first.Timeouts, first.ConnectionErrors, first.BodyTooLarge));
        Assert.Equal(new Dictionary<int, int> { [200] = 2, [503] = 1 }, first.StatusCodes);
        var histogram = LatencyHistogram.Decode(first.Histogram);
        Assert.Equal(3, histogram.TotalCount);
        Assert.Equal(20_000, histogram.MaxValue);

        // Cancelled is not counted at all; a connection error is counted but has no latency.
        var second = rows[1];
        Assert.Equal((3, 0, 0, 1, 1, 1), (second.Requests, second.Successes, second.HttpErrors, second.Timeouts, second.ConnectionErrors, second.BodyTooLarge));
        Assert.Equal(new Dictionary<int, int> { [200] = 1 }, second.StatusCodes);
        Assert.Equal(2, LatencyHistogram.Decode(second.Histogram).TotalCount);
    }

    [Fact]
    public void A_missing_value_is_counted_with_its_status_and_latency_and_cleared_after_the_second()
    {
        var recorder = new MetricsRecorder(1);
        recorder.Record(0, RequestOutcome.ExtractionError, 200, 4_000);

        var row = recorder.Flush(0, 1)[0];

        Assert.Equal((1, 0, 1), (row.Requests, row.Successes, row.ExtractionErrors));
        Assert.Equal(1, row.StatusCodes[200]);
        Assert.Equal(1, LatencyHistogram.Decode(row.Histogram).TotalCount);
        recorder.Flush(1, 1);
        Assert.Equal(0, recorder.Flush(2, 1)[0].ExtractionErrors);
    }

    [Fact]
    public void Flushing_starts_a_clean_second()
    {
        var recorder = new MetricsRecorder(1);
        recorder.Record(0, RequestOutcome.Success, 200, 1_000);
        recorder.Flush(0, 1);

        Assert.False(recorder.HasPendingRequests());
        var next = recorder.Flush(1, 1)[0];
        Assert.Equal(0, next.Requests);
        Assert.Empty(next.StatusCodes);
        Assert.Equal(0, LatencyHistogram.Decode(next.Histogram).TotalCount);

        // The reused interval records again normally.
        recorder.Record(0, RequestOutcome.Success, 204, 2_000);
        Assert.True(recorder.HasPendingRequests());
        Assert.Equal(1, recorder.Flush(2, 1)[0].Requests);
    }

    [Fact]
    public void Unusual_status_codes_are_collected_under_zero()
    {
        var recorder = new MetricsRecorder(1);
        recorder.Record(0, RequestOutcome.HttpError, 999, 1_000);

        Assert.Equal(new Dictionary<int, int> { [0] = 1 }, recorder.Flush(0, 1)[0].StatusCodes);
    }

    [Fact]
    public async Task Concurrent_recording_while_flushing_loses_or_duplicates_nothing()
    {
        var recorder = new MetricsRecorder(2);
        using var stop = new CancellationTokenSource();
        const int writers = 8;
        const int perWriter = 200_000;

        var recording = Enumerable.Range(0, writers).Select(w => Task.Run(() =>
        {
            for (var i = 0; i < perWriter; i++)
            {
                recorder.Record(i % 2, RequestOutcome.Success, 200, 1_000 + w);
            }
        })).ToArray();

        long requests = 0, histogramCount = 0, status200 = 0;
        var second = 0;
        void Collect(IReadOnlyList<Contracts.Agents.StepSecond> rows)
        {
            foreach (var row in rows)
            {
                requests += row.Requests;
                histogramCount += LatencyHistogram.Decode(row.Histogram).TotalCount;
                status200 += row.StatusCodes.GetValueOrDefault(200);
            }
        }

        while (!recording.All(t => t.IsCompleted))
        {
            Collect(recorder.Flush(second++, writers));
            await Task.Yield();
        }

        await Task.WhenAll(recording);
        Collect(recorder.Flush(second, 0));

        Assert.True(second > 1, "the test should flush while writers are active");
        Assert.Equal(writers * perWriter, requests);
        Assert.Equal(writers * perWriter, histogramCount);
        Assert.Equal(writers * perWriter, status200);
    }
}
