using System.Numerics;

namespace Breakpoint.Engine.Metrics;

/// <summary>
/// Latency distribution in microseconds with 3 significant digits (ADR-022, ADR-033). Values below
/// 2 048 µs are counted exactly; above that every power of two is split into 1 024 equal sub-buckets,
/// so a recorded value is off by at most 1/1024 of itself (~0.1 %). Histograms of the same layout
/// merge exactly by adding counts, which is what makes "p95 of the whole run" correct: percentiles
/// themselves can never be averaged.
/// </summary>
/// <remarks>
/// <see cref="Record"/> is thread-safe and lock-free (atomic increments), so many virtual users can
/// record into one histogram. <see cref="Add"/>, <see cref="Reset"/> and the readers are not safe
/// against concurrent <see cref="Record"/> calls; the caller must ensure recording has stopped.
/// </remarks>
public sealed class LatencyHistogram
{
    /// <summary>60 s. Bigger values are clamped (the request timeout is at most 30 s anyway).</summary>
    public const long MaxTrackableMicroseconds = 60_000_000;

    /// <summary>Layout version written first by <see cref="Encode"/>; bump it when the bucket layout changes.</summary>
    public const byte EncodingVersion = 1;

    private const int SubBucketHalfCountMagnitude = 10;
    private const int SubBucketHalfCount = 1 << SubBucketHalfCountMagnitude; // 1 024
    private const int SubBucketCount = SubBucketHalfCount * 2;               // 2 048, the exact region
    private const int FirstLogExponent = SubBucketHalfCountMagnitude + 1;     // 2^11 = 2 048

    /// <summary>Number of buckets (17 192 for the 60 s range).</summary>
    public static readonly int BucketCount = IndexOf(MaxTrackableMicroseconds) + 1;

    private readonly long[] _counts = new long[BucketCount];
    private long _totalCount;
    private long _max;

    public long TotalCount => Volatile.Read(ref _totalCount);

    /// <summary>The largest recorded value, exact (not rounded to its bucket).</summary>
    public long MaxValue => Volatile.Read(ref _max);

    /// <summary>Thread-safe, allocation-free. Negative values count as 0, values above the range as the maximum.</summary>
    public void Record(long microseconds)
    {
        var value = Math.Clamp(microseconds, 0, MaxTrackableMicroseconds);
        Interlocked.Increment(ref _counts[IndexOf(value)]);
        Interlocked.Increment(ref _totalCount);

        var max = Volatile.Read(ref _max);
        while (value > max)
        {
            var seen = Interlocked.CompareExchange(ref _max, value, max);
            if (seen == max)
            {
                break;
            }

            max = seen;
        }
    }

    /// <summary>
    /// The smallest recorded value such that <paramref name="percentile"/> % of all values are less than
    /// or equal to it, reported as the upper edge of its bucket (never below the true value, never above
    /// <see cref="MaxValue"/>). 0 for an empty histogram.
    /// </summary>
    public long ValueAtPercentile(double percentile)
    {
        if (!double.IsFinite(percentile) || percentile < 0 || percentile > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(percentile), percentile, "Percentile must be between 0 and 100.");
        }

        var total = TotalCount;
        if (total == 0)
        {
            return 0;
        }

        // Rank of the wanted value (1-based); at least the first value, at most the last one.
        var rank = Math.Clamp((long)Math.Ceiling(percentile / 100.0 * total), 1, total);
        long cumulative = 0;
        for (var i = 0; i < _counts.Length; i++)
        {
            cumulative += _counts[i];
            if (cumulative >= rank)
            {
                return Math.Min(HighestEquivalentValue(i), MaxValue);
            }
        }

        return MaxValue;
    }

    /// <summary>Adds all counts of <paramref name="other"/> (exact merge).</summary>
    public void Add(LatencyHistogram other)
    {
        ArgumentNullException.ThrowIfNull(other);
        for (var i = 0; i < _counts.Length; i++)
        {
            _counts[i] += other._counts[i];
        }

        _totalCount += other._totalCount;
        _max = Math.Max(_max, other._max);
    }

    public void Reset()
    {
        Array.Clear(_counts);
        _totalCount = 0;
        _max = 0;
    }

    /// <summary>
    /// Compact form for the agent protocol and the <c>varbinary</c> column: version byte, max value,
    /// then (index gap, count) pairs of the non-empty buckets, all as unsigned LEB128 varints. A second
    /// with 300 requests typically takes well under 1 KB.
    /// </summary>
    public byte[] Encode()
    {
        var nonEmpty = 0;
        foreach (var count in _counts)
        {
            if (count != 0)
            {
                nonEmpty++;
            }
        }

        // Upper bound: version + max (≤ 10 bytes) + per bucket a gap (≤ 3 bytes) and a count (≤ 10 bytes).
        var buffer = new byte[1 + 10 + nonEmpty * 13];
        var position = 0;
        buffer[position++] = EncodingVersion;
        WriteVarint(buffer, ref position, (ulong)_max);

        var previous = -1;
        for (var i = 0; i < _counts.Length; i++)
        {
            if (_counts[i] == 0)
            {
                continue;
            }

            WriteVarint(buffer, ref position, (ulong)(i - previous - 1));
            WriteVarint(buffer, ref position, (ulong)_counts[i]);
            previous = i;
        }

        return buffer.AsSpan(0, position).ToArray();
    }

    /// <summary>Parses <see cref="Encode"/> output. Input comes from the network: anything inconsistent is a <see cref="FormatException"/>.</summary>
    public static LatencyHistogram Decode(ReadOnlySpan<byte> data)
    {
        var histogram = new LatencyHistogram();
        DecodeInto(data, histogram);
        return histogram;
    }

    /// <summary>Like <see cref="Decode"/>, but reuses <paramref name="target"/> (reset first) to avoid a 137 KB allocation.</summary>
    public static void DecodeInto(ReadOnlySpan<byte> data, LatencyHistogram target)
    {
        ArgumentNullException.ThrowIfNull(target);
        target.Reset();
        target.AddEncoded(data);
    }

    /// <summary>
    /// Adds the counts of an <see cref="Encode"/>d histogram (exact merge, like <see cref="Add"/>), touching only
    /// its non-empty buckets: merging hundreds of stored seconds stays proportional to their size, not to the
    /// 17 192 buckets each. The input is checked completely before anything is added, so on a
    /// <see cref="FormatException"/> this histogram is unchanged.
    /// </summary>
    public void AddEncoded(ReadOnlySpan<byte> data)
    {
        var (total, max) = Validate(data);
        if (total > long.MaxValue / 2 - _totalCount)
        {
            throw new FormatException("Histogram total is out of range.");
        }

        var position = 1;
        ReadVarint(data, ref position);
        var index = -1;
        while (position < data.Length)
        {
            index += (int)ReadVarint(data, ref position) + 1;
            _counts[index] += (long)ReadVarint(data, ref position);
        }

        _totalCount += total;
        _max = Math.Max(_max, max);
    }

    /// <summary>Checks an encoded histogram without writing anything; returns its total count and max.</summary>
    private static (long Total, long Max) Validate(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty || data[0] != EncodingVersion)
        {
            throw new FormatException("Unknown histogram encoding.");
        }

        var position = 1;
        var max = ReadVarint(data, ref position);
        if (max > MaxTrackableMicroseconds)
        {
            throw new FormatException("Histogram max is out of range.");
        }

        long total = 0;
        var index = -1;
        while (position < data.Length)
        {
            var gap = ReadVarint(data, ref position);
            var count = ReadVarint(data, ref position);
            if (gap >= (ulong)BucketCount || count == 0 || count > long.MaxValue / 2)
            {
                throw new FormatException("Histogram bucket is out of range.");
            }

            index += (int)gap + 1;
            if (index >= BucketCount)
            {
                throw new FormatException("Histogram bucket is out of range.");
            }

            total += (long)count;
            if (total > long.MaxValue / 2)
            {
                throw new FormatException("Histogram total is out of range.");
            }
        }

        // The exact max must lie in the highest non-empty bucket, and an empty histogram has max 0.
        var consistent = index < 0
            ? max == 0
            : max >= (ulong)LowestEquivalentValue(index) && max <= (ulong)HighestEquivalentValue(index);
        if (!consistent)
        {
            throw new FormatException("Histogram max does not match its buckets.");
        }

        return (total, (long)max);
    }

    /// <summary>Bucket of a value in [0, <see cref="MaxTrackableMicroseconds"/>].</summary>
    internal static int IndexOf(long value)
    {
        if (value < SubBucketCount)
        {
            return (int)value;
        }

        var exponent = 63 - BitOperations.LeadingZeroCount((ulong)value);  // floor(log2(value)) ≥ 11
        var subBucket = (int)(value >> (exponent - SubBucketHalfCountMagnitude)); // in [1 024, 2 047]
        return SubBucketCount + ((exponent - FirstLogExponent) * SubBucketHalfCount) + (subBucket - SubBucketHalfCount);
    }

    internal static long LowestEquivalentValue(int index)
    {
        if (index < SubBucketCount)
        {
            return index;
        }

        var offset = index - SubBucketCount;
        var exponent = FirstLogExponent + (offset / SubBucketHalfCount);
        var subBucket = SubBucketHalfCount + (offset % SubBucketHalfCount);
        return (long)subBucket << (exponent - SubBucketHalfCountMagnitude);
    }

    internal static long HighestEquivalentValue(int index)
    {
        if (index < SubBucketCount)
        {
            return index;
        }

        var exponent = FirstLogExponent + ((index - SubBucketCount) / SubBucketHalfCount);
        return LowestEquivalentValue(index) + (1L << (exponent - SubBucketHalfCountMagnitude)) - 1;
    }

    private static void WriteVarint(byte[] buffer, ref int position, ulong value)
    {
        while (value >= 0x80)
        {
            buffer[position++] = (byte)(value | 0x80);
            value >>= 7;
        }

        buffer[position++] = (byte)value;
    }

    private static ulong ReadVarint(ReadOnlySpan<byte> data, ref int position)
    {
        ulong result = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            if (position >= data.Length)
            {
                throw new FormatException("Truncated histogram.");
            }

            var b = data[position++];
            result |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                return result;
            }
        }

        throw new FormatException("Histogram varint is too long.");
    }
}
