using System.Collections.Concurrent;
using System.Diagnostics;

namespace LibFopSLop.Avalonia.Services;

/// <summary>
/// Diagnostics: where a world texture's time goes from the first request to its first GPU upload (renderer-todo F1,
/// "attribute a cold-cache arrival"). Each stage stamp is one dictionary lookup and a timestamp; finished traces go into
/// a fixed ring, summarised separately for network loads and disk-cache loads. Only the first load of an asset is
/// traced (reloads after evictions and demand upgrades are not arrivals).
/// </summary>
internal static class TextureLoadTrace
{
    private const int RingSize = 4096;
    private const int MaximumOpenTraces = 65536;

    private static readonly ConcurrentDictionary<Guid, Trace> s_open = new();
    private static readonly ConcurrentDictionary<Guid, byte> s_seen = new();
    private static readonly Finished[] s_ring = new Finished[RingSize];
    private static readonly Lock s_ringGate = new();
    private static int s_ringCount;
    private static int s_ringNext;
    private static long s_finished;
    private static long s_dropped;

    /// <summary>Stage durations in Stopwatch ticks; -1 when the stage did not happen.</summary>
    private readonly record struct Finished(
        bool Network,
        long Queue,
        long Probe,
        long Fetch,
        long DecodeWait,
        long Decode,
        long Handoff,
        long Referenced,
        long Upload,
        long Total);

    private sealed class Trace
    {
        public long Queued;
        public long Started;
        public long FetchTicks;
        public long FirstFetchStart;
        public long DecodeWaitTicks;
        public long DecodeTicks;
        public long Completed;
        public long Applied;
        public long Enqueued;
        public bool Network;
    }

    public static void Queued(Guid id)
    {
        if (id == Guid.Empty || s_seen.TryAdd(id, 0) == false)
        {
            return;
        }

        if (s_open.Count >= MaximumOpenTraces)
        {
            Interlocked.Increment(ref s_dropped);
            return;
        }

        s_open.TryAdd(id, new Trace { Queued = Stopwatch.GetTimestamp() });
    }

    public static void Started(Guid id)
    {
        if (s_open.TryGetValue(id, out var trace) && trace.Started == 0)
        {
            trace.Started = Stopwatch.GetTimestamp();
        }
    }

    /// <summary>Returns the start stamp for <see cref="FetchEnd"/> (0 when the asset is not traced).</summary>
    public static long FetchStart(Guid id)
    {
        if (s_open.TryGetValue(id, out var trace) == false)
        {
            return 0;
        }

        var now = Stopwatch.GetTimestamp();
        if (trace.FirstFetchStart == 0)
        {
            trace.FirstFetchStart = now;
        }

        trace.Network = true;
        return now;
    }

    public static void FetchEnd(Guid id, long started)
    {
        if (started != 0 && s_open.TryGetValue(id, out var trace))
        {
            Interlocked.Add(ref trace.FetchTicks, Stopwatch.GetTimestamp() - started);
        }
    }

    public static void Decoded(Guid id, long waitTicks, long decodeTicks)
    {
        if (s_open.TryGetValue(id, out var trace))
        {
            Interlocked.Add(ref trace.DecodeWaitTicks, waitTicks);
            Interlocked.Add(ref trace.DecodeTicks, decodeTicks);
        }
    }

    public static void Completed(Guid id)
    {
        if (s_open.TryGetValue(id, out var trace) && trace.Completed == 0)
        {
            trace.Completed = Stopwatch.GetTimestamp();
        }
    }

    /// <summary>The scene accepted the texture (WorldScene.ApplyTexture).</summary>
    public static void Applied(Guid id)
    {
        if (s_open.IsEmpty == false && s_open.TryGetValue(id, out var trace) && trace.Applied == 0 && trace.Completed != 0)
        {
            trace.Applied = Stopwatch.GetTimestamp();
        }
    }

    /// <summary>The renderer queued the texture for upload (a drawn mesh references it).</summary>
    public static void Enqueued(Guid id)
    {
        if (s_open.IsEmpty == false && s_open.TryGetValue(id, out var trace) && trace.Enqueued == 0 && trace.Applied != 0)
        {
            trace.Enqueued = Stopwatch.GetTimestamp();
        }
    }

    /// <summary>The renderer made its first GPU upload of the texture; closes the trace.</summary>
    public static void Uploaded(Guid id)
    {
        if (s_open.IsEmpty == true || s_open.TryRemove(id, out var trace) == false || trace.Completed == 0)
        {
            return;
        }

        var now = Stopwatch.GetTimestamp();
        var started = trace.Started == 0 ? trace.Queued : trace.Started;
        var probeEnd = trace.FirstFetchStart != 0 ? trace.FirstFetchStart : trace.Completed;
        var applied = trace.Applied == 0 ? now : trace.Applied;
        var finished = new Finished(
            trace.Network,
            started - trace.Queued,
            trace.Network ? probeEnd - started : trace.Completed - started,
            trace.Network ? trace.FetchTicks : -1,
            trace.DecodeTicks > 0 ? trace.DecodeWaitTicks : -1,
            trace.DecodeTicks > 0 ? trace.DecodeTicks : -1,
            applied - trace.Completed,
            trace.Enqueued == 0 ? -1 : trace.Enqueued - applied,
            now - (trace.Enqueued == 0 ? applied : trace.Enqueued),
            now - trace.Queued);
        lock (s_ringGate)
        {
            s_ring[s_ringNext] = finished;
            s_ringNext = (s_ringNext + 1) % RingSize;
            s_ringCount = Math.Min(s_ringCount + 1, RingSize);
            s_finished++;
        }
    }

    public static void Reset()
    {
        s_open.Clear();
        s_seen.Clear();
        lock (s_ringGate)
        {
            s_ringCount = 0;
            s_ringNext = 0;
            s_finished = 0;
        }
    }

    public static object Describe()
    {
        Finished[] samples;
        long finished;
        lock (s_ringGate)
        {
            samples = new Finished[s_ringCount];
            for (var index = 0; index < s_ringCount; index++)
            {
                samples[index] = s_ring[(s_ringNext - s_ringCount + index + RingSize) % RingSize];
            }

            finished = s_finished;
        }

        return new
        {
            finished,
            open = s_open.Count,
            dropped = Interlocked.Read(ref s_dropped),
            window = samples.Length,
            note = "ms per stage over the last window: p50/p90/mean; queue = waiting for a download slot, probe = disk-cache"
                + " reads before the fetch (or the whole cache load), handoff = asset done to scene apply, referenced = scene"
                + " apply to the upload queue (a drawn mesh references it), upload = upload queue to first GPU upload",
            network = Summarise(samples.Where(sample => sample.Network).ToArray()),
            cache = Summarise(samples.Where(sample => sample.Network == false).ToArray()),
        };
    }

    private static object Summarise(Finished[] samples)
    {
        return new
        {
            count = samples.Length,
            queue = Stage(samples, sample => sample.Queue),
            probe = Stage(samples, sample => sample.Probe),
            fetch = Stage(samples, sample => sample.Fetch),
            decodeWait = Stage(samples, sample => sample.DecodeWait),
            decode = Stage(samples, sample => sample.Decode),
            handoff = Stage(samples, sample => sample.Handoff),
            referenced = Stage(samples, sample => sample.Referenced),
            upload = Stage(samples, sample => sample.Upload),
            total = Stage(samples, sample => sample.Total),
        };
    }

    private static object? Stage(Finished[] samples, Func<Finished, long> select)
    {
        var values = samples.Select(select).Where(value => value >= 0).Select(Milliseconds).ToArray();
        if (values.Length == 0)
        {
            return null;
        }

        Array.Sort(values);
        return new
        {
            p50 = values[values.Length / 2],
            p90 = values[Math.Min(values.Length - 1, values.Length * 9 / 10)],
            mean = Math.Round(values.Average(), 1),
        };
    }

    private static double Milliseconds(long ticks) => Math.Round(ticks * 1000.0 / Stopwatch.Frequency, 1);
}
