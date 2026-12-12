using Breakpoint.Engine.Metrics;

namespace Breakpoint.Engine.Tests.Metrics;

public sealed class LatencyHistogramTests
{
    private static LatencyHistogram With(params long[] values)
    {
        var histogram = new LatencyHistogram();
        foreach (var value in values)
        {
            histogram.Record(value);
        }

        return histogram;
    }

    [Fact]
    public void An_empty_histogram_reports_zero()
    {
        var histogram = new LatencyHistogram();

        Assert.Equal(0, histogram.TotalCount);
        Assert.Equal(0, histogram.MaxValue);
        Assert.Equal(0, histogram.ValueAtPercentile(95));
    }

    [Fact]
    public void Percentiles_of_1_to_100_ms_match_the_textbook_definition()
    {
        // 100 values 1 000, 2 000, ..., 100 000 µs: p50 is the 50th value, p95 the 95th, p99 the 99th.
        var histogram = With([.. Enumerable.Range(1, 100).Select(i => i * 1_000L)]);

        Assert.Equal(100, histogram.TotalCount);
        AssertWithinBucket(50_000, histogram.ValueAtPercentile(50));
        AssertWithinBucket(95_000, histogram.ValueAtPercentile(95));
        AssertWithinBucket(99_000, histogram.ValueAtPercentile(99));
        Assert.Equal(100_000, histogram.ValueAtPercentile(100));
        Assert.Equal(100_000, histogram.MaxValue);
        AssertWithinBucket(1_000, histogram.ValueAtPercentile(0));
    }

    [Fact]
    public void Values_below_2048_microseconds_are_exact()
    {
        var histogram = With(0, 1, 7, 2_047, 2_047);

        Assert.Equal(0, histogram.ValueAtPercentile(20));
        Assert.Equal(1, histogram.ValueAtPercentile(40));
        Assert.Equal(7, histogram.ValueAtPercentile(60));
        Assert.Equal(2_047, histogram.ValueAtPercentile(80));
    }

    [Fact]
    public void A_percentile_is_never_reported_above_the_true_max()
    {
        // 100 003 µs sits in a 64 µs wide bucket; its upper edge (100 031) must not leak out.
        var histogram = With(100_003);

        Assert.Equal(100_003, histogram.ValueAtPercentile(50));
    }

    [Fact]
    public void Relative_error_stays_within_three_significant_digits_across_the_range()
    {
        for (var value = 1L; value <= LatencyHistogram.MaxTrackableMicroseconds; value = (value * 11 / 10) + 1)
        {
            var index = LatencyHistogram.IndexOf(value);
            var low = LatencyHistogram.LowestEquivalentValue(index);
            var high = LatencyHistogram.HighestEquivalentValue(index);

            Assert.InRange(value, low, high);
            Assert.True(high - low <= Math.Max(0, low / 1024.0), $"bucket {low}..{high} of {value} is too wide");
        }
    }

    [Fact]
    public void Buckets_are_contiguous_and_cover_the_whole_range()
    {
        for (var index = 1; index < LatencyHistogram.BucketCount; index++)
        {
            Assert.Equal(LatencyHistogram.HighestEquivalentValue(index - 1) + 1, LatencyHistogram.LowestEquivalentValue(index));
        }

        Assert.Equal(0, LatencyHistogram.LowestEquivalentValue(0));
        Assert.True(LatencyHistogram.HighestEquivalentValue(LatencyHistogram.BucketCount - 1) >= LatencyHistogram.MaxTrackableMicroseconds);
        Assert.Equal(17_192, LatencyHistogram.BucketCount);
    }

    [Fact]
    public void Out_of_range_values_are_clamped()
    {
        var histogram = With(-5, 90_000_000);

        Assert.Equal(0, histogram.ValueAtPercentile(50));
        Assert.Equal(LatencyHistogram.MaxTrackableMicroseconds, histogram.MaxValue);
    }

    [Fact]
    public void Merging_equals_recording_everything_into_one_histogram()
    {
        // This is why the platform stores histograms: the p95 of two seconds is NOT the mean of their p95s.
        var fast = With([.. Enumerable.Repeat(10_000L, 90)]);
        var slow = With([.. Enumerable.Repeat(900_000L, 10)]);
        var all = With([.. Enumerable.Repeat(10_000L, 90), .. Enumerable.Repeat(900_000L, 10)]);

        var merged = new LatencyHistogram();
        merged.Add(fast);
        merged.Add(slow);

        Assert.Equal(all.TotalCount, merged.TotalCount);
        Assert.Equal(all.MaxValue, merged.MaxValue);
        Assert.Equal(all.ValueAtPercentile(95), merged.ValueAtPercentile(95));
        AssertWithinBucket(900_000, merged.ValueAtPercentile(95));
        Assert.NotEqual((fast.ValueAtPercentile(95) + slow.ValueAtPercentile(95)) / 2, merged.ValueAtPercentile(95));
    }

    [Fact]
    public async Task Concurrent_recording_loses_no_values()
    {
        var histogram = new LatencyHistogram();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
        {
            for (var i = 0; i < 50_000; i++)
            {
                histogram.Record(1_000 + (i % 3_000) + worker);
            }
        })));

        Assert.Equal(400_000, histogram.TotalCount);
        Assert.Equal(1_000 + 2_999 + 7, histogram.MaxValue);
    }

    [Fact]
    public void Encode_and_decode_round_trip()
    {
        var original = With(0, 3, 2_048, 2_049, 150_000, 150_000, 29_999_999, LatencyHistogram.MaxTrackableMicroseconds);

        var decoded = LatencyHistogram.Decode(original.Encode());

        Assert.Equal(original.TotalCount, decoded.TotalCount);
        Assert.Equal(original.MaxValue, decoded.MaxValue);
        foreach (var percentile in new[] { 0, 10, 25, 50, 75, 90, 95, 99, 100.0 })
        {
            Assert.Equal(original.ValueAtPercentile(percentile), decoded.ValueAtPercentile(percentile));
        }
    }

    [Fact]
    public void An_empty_histogram_round_trips_in_two_bytes()
    {
        var bytes = new LatencyHistogram().Encode();

        Assert.Equal([LatencyHistogram.EncodingVersion, 0], bytes);
        Assert.Equal(0, LatencyHistogram.Decode(bytes).TotalCount);
    }

    [Fact]
    public void A_busy_second_encodes_compactly()
    {
        // 300 requests spread between 20 and 400 ms: the size the agent sends per step and second.
        var histogram = With([.. Enumerable.Range(0, 300).Select(i => 20_000L + (i * 1_270))]);

        Assert.True(histogram.Encode().Length < 1_500);
    }

    [Fact]
    public void DecodeInto_replaces_previous_contents()
    {
        var target = With(5, 5, 5);

        LatencyHistogram.DecodeInto(With(7).Encode(), target);

        Assert.Equal(1, target.TotalCount);
        Assert.Equal(7, target.MaxValue);
    }

    public static TheoryData<byte[]> Malformed => new()
    {
        Array.Empty<byte>(),                        // nothing
        new byte[] { 2, 0 },                        // unknown version
        new byte[] { 1 },                           // truncated: no max
        new byte[] { 1, 5 },                        // max without buckets
        new byte[] { 1, 5, 0, 1 },                  // max 5 but the only bucket is 0
        new byte[] { 1, 0, 0 },                     // gap without count
        new byte[] { 1, 0, 0, 0 },                  // zero count
        new byte[] { 1, 0, 0xFF, 0xFF, 0x7F, 1 },   // gap beyond the last bucket
        new byte[] { 1, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x01 }, // varint too long
        new byte[] { 1, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F }, // max beyond 60 s
    };

    [Theory]
    [MemberData(nameof(Malformed))]
    public void Decode_rejects_malformed_input(byte[] data)
    {
        Assert.Throws<FormatException>(() => LatencyHistogram.Decode(data));
    }

    [Fact]
    public void AddEncoded_merges_exactly_like_Add()
    {
        var a = With(100, 2_500, 70_000, 70_000);
        var b = With(1, 3_000_000);
        var expected = With(100, 2_500, 70_000, 70_000);
        expected.Add(b);

        a.AddEncoded(b.Encode());
        a.AddEncoded(new LatencyHistogram().Encode());

        Assert.Equal(expected.TotalCount, a.TotalCount);
        Assert.Equal(expected.MaxValue, a.MaxValue);
        Assert.Equal(expected.Encode(), a.Encode());
    }

    [Fact]
    public void AddEncoded_keeps_a_larger_max_already_recorded()
    {
        var target = With(9_000_000);

        target.AddEncoded(With(5).Encode());

        Assert.Equal(9_000_000, target.MaxValue);
        Assert.Equal(2, target.TotalCount);
    }

    [Theory]
    [MemberData(nameof(Malformed))]
    public void AddEncoded_leaves_the_histogram_unchanged_on_malformed_input(byte[] data)
    {
        var target = With(42, 42_000);
        var before = target.Encode();

        Assert.Throws<FormatException>(() => target.AddEncoded(data));

        Assert.Equal(before, target.Encode());
        Assert.Equal(2, target.TotalCount);
    }

    [Fact]
    public void AddEncoded_rejects_a_valid_bucket_list_followed_by_garbage_without_adding_anything()
    {
        var target = With(42);
        var valid = With(10, 20).Encode();
        byte[] trailingGap = [.. valid, 3];

        Assert.Throws<FormatException>(() => target.AddEncoded(trailingGap));

        Assert.Equal(1, target.TotalCount);
        Assert.Equal(42, target.MaxValue);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(100.1)]
    [InlineData(double.NaN)]
    public void Invalid_percentiles_are_rejected(double percentile) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new LatencyHistogram().ValueAtPercentile(percentile));

    /// <summary>Reported values are the upper edge of the bucket: never below the true value, at most 0.1 % above it.</summary>
    private static void AssertWithinBucket(long expected, long actual) =>
        Assert.InRange(actual, expected, expected + (expected / 1024));
}
