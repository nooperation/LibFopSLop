using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using System.Runtime.InteropServices;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Diagnostics: samples managed allocations for a window through the runtime's GCAllocationTick events
    /// (one event per ~100 KB allocated per heap kind, carrying the type of the allocation that crossed the
    /// threshold) and aggregates the sampled bytes by type, heap kind and allocating thread. It only answers
    /// "what is producing the garbage", not "what is alive"; sampled totals approximate the real volume.
    /// Uses the in-box EventListener, so no profiler or extra package is needed.
    /// </summary>
    internal static class AllocationSampler
    {
        private const string RuntimeSourceName = "Microsoft-Windows-DotNETRuntime";
        private const long GcKeyword = 0x1;
        private static readonly ConcurrentDictionary<int, string> s_threadNames = new();

        /// <summary>Labels the calling thread in samples (event thread ids are OS ids, not managed ids).</summary>
        public static void NameCurrentThread(string name)
        {
            if (OperatingSystem.IsWindows() == true)
            {
                s_threadNames.TryAdd((int)GetCurrentThreadId(), name);
            }
        }

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        public static async Task<object> SampleAsync(TimeSpan window, int top)
        {
            var threadNames = s_threadNames;
            using var listener = new Listener();
            var startedTotal = GC.GetTotalAllocatedBytes(precise: false);
            await Task.Delay(window).ConfigureAwait(false);
            listener.Stop();
            var actualTotal = GC.GetTotalAllocatedBytes(precise: false) - startedTotal;
            var samples = listener.Snapshot();
            var sampledTotal = samples.Sum(x => x.Bytes);

            object Rows(IEnumerable<IGrouping<string, Sample>> groups) => groups
                .Select(g => new { name = g.Key, bytes = g.Sum(x => x.Bytes), samples = g.Sum(x => x.Count) })
                .OrderByDescending(x => x.bytes)
                .Take(top)
                .ToArray();

            string ThreadName(int id) => threadNames.TryGetValue(id, out var name) ? name : "other";

            return new
            {
                windowSeconds = window.TotalSeconds,
                allocatedBytes = actualTotal,
                allocatedBytesPerSecond = (long)(actualTotal / window.TotalSeconds),
                sampledBytes = sampledTotal,
                droppedEvents = listener.Dropped,
                byType = Rows(samples.GroupBy(x => $"{x.TypeName} ({(x.Large ? "large" : "small")})")),
                byThread = Rows(samples.GroupBy(x => ThreadName(x.ThreadId))),
                byThreadAndType = Rows(samples.GroupBy(x => $"{ThreadName(x.ThreadId)} | {x.TypeName}")),
            };
        }

        private readonly record struct Key(string TypeName, bool Large, int ThreadId);

        private sealed record Sample(string TypeName, bool Large, int ThreadId, long Bytes, long Count);

        private sealed class Listener : EventListener
        {
            private readonly ConcurrentDictionary<Key, (long Bytes, long Count)> _samples = new();
            private volatile bool _stopped;
            private long _dropped;

            public long Dropped => Interlocked.Read(ref _dropped);

            public void Stop()
            {
                _stopped = true;
            }

            public List<Sample> Snapshot() => _samples
                .Select(x => new Sample(x.Key.TypeName, x.Key.Large, x.Key.ThreadId, x.Value.Bytes, x.Value.Count))
                .ToList();

            protected override void OnEventSourceCreated(EventSource eventSource)
            {
                if (eventSource.Name == RuntimeSourceName)
                {
                    // AllocationTick is a Verbose event under the GC keyword.
                    EnableEvents(eventSource, EventLevel.Verbose, (EventKeywords)GcKeyword);
                }
            }

            protected override void OnEventWritten(EventWrittenEventArgs eventData)
            {
                if (_stopped == true
                    || eventData.EventName is null
                    || eventData.EventName.StartsWith("GCAllocationTick", StringComparison.Ordinal) == false
                    || eventData.Payload is null
                    || eventData.PayloadNames is null)
                {
                    return;
                }

                try
                {
                    long amount = 0;
                    var kind = 0u;
                    var typeName = "?";
                    for (var index = 0; index < eventData.PayloadNames.Count; index++)
                    {
                        switch (eventData.PayloadNames[index])
                        {
                            case "AllocationAmount64":
                                amount = Convert.ToInt64(eventData.Payload[index]);
                                break;
                            case "AllocationAmount" when amount == 0:
                                amount = Convert.ToInt64(eventData.Payload[index]);
                                break;
                            case "AllocationKind":
                                kind = Convert.ToUInt32(eventData.Payload[index]);
                                break;
                            case "TypeName":
                                typeName = eventData.Payload[index] as string ?? "?";
                                break;
                        }
                    }

                    // Kind 0 = small object heap, 1 = large object heap, 2 = pinned object heap.
                    var key = new Key(typeName, kind == 1, (int)eventData.OSThreadId);
                    _samples.AddOrUpdate(key, (amount, 1), (_, value) => (value.Bytes + amount, value.Count + 1));
                }
                catch (Exception)
                {
                    Interlocked.Increment(ref _dropped);
                }
            }
        }
    }
}
