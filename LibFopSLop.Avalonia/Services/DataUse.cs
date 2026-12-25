using System.Diagnostics.Tracing;
using System.Globalization;
using System.Text.Json;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Bytes from and to the network.</summary>
    public readonly record struct DataAmount(long In, long Out)
    {
        public long Total => In + Out;

        public static DataAmount operator +(DataAmount one, DataAmount other) => new(one.In + other.In, one.Out + other.Out);

        public static DataAmount operator -(DataAmount one, DataAmount other) => new(one.In - other.In, one.Out - other.Out);

        public override string ToString() => $"{Format(In)} in, {Format(Out)} out";

        /// <summary>In thousands, as data plans are sold.</summary>
        public static string Format(long bytes) => bytes switch
        {
            < 1_000_000 => string.Create(CultureInfo.CurrentCulture, $"{bytes / 1e3:0} kB"),
            < 1_000_000_000 => string.Create(CultureInfo.CurrentCulture, $"{bytes / 1e6:0.0} MB"),
            _ => string.Create(CultureInfo.CurrentCulture, $"{bytes / 1e9:0.00} GB"),
        };
    }

    /// <summary>
    /// How much the viewer has sent and received: since it started, and by day in a small file, for people whose line is metered.
    /// The numbers are the runtime's own socket counters, so they hold everything: the grid, textures, voice and music. Packet
    /// headers are not in them.
    /// </summary>
    public sealed class DataUse : IDisposable
    {
        private const int KeptDays = 62;
        private static readonly TimeSpan s_saveInterval = TimeSpan.FromMinutes(2);

        private readonly Lock _gate = new();
        private readonly string _path;
        private readonly TimeProvider _clock;
        private readonly SocketCounters? _counters;
        private SortedDictionary<DateOnly, DataAmount> _days = [];
        private DataAmount _session;
        private DataAmount _unsaved;
        private long _savedAt;

        public DataUse(string path, TimeProvider? clock = null, bool listen = true)
        {
            _path = path;
            _clock = clock ?? TimeProvider.System;
            _savedAt = _clock.GetTimestamp();
            _days = Read(path);
            _counters = listen ? new SocketCounters(Note) : null;
        }

        /// <summary>The one that runs with the viewer.</summary>
        public static DataUse? Current { get; private set; }

        public static void Start(string path) => Current ??= new DataUse(path);

        public DataAmount Session
        {
            get
            {
                lock (_gate)
                {
                    return _session;
                }
            }
        }

        public DataAmount Today => Sum(static (day, today) => day == today);

        public DataAmount ThisMonth => Sum(static (day, today) => day.Year == today.Year && day.Month == today.Month);

        private DateOnly Day => DateOnly.FromDateTime(_clock.GetLocalNow().DateTime);

        /// <summary>The totals since the start of the program.</summary>
        internal void Note(DataAmount total)
        {
            lock (_gate)
            {
                var added = total - _session;
                if (added.In < 0 || added.Out < 0 || added.Total == 0)
                {
                    return;
                }

                _session = total;
                _unsaved += added;
                _days[Day] = _days.GetValueOrDefault(Day) + added;
                if (_clock.GetElapsedTime(_savedAt) >= s_saveInterval)
                {
                    Save();
                }
            }
        }

        private DataAmount Sum(Func<DateOnly, DateOnly, bool> counts)
        {
            lock (_gate)
            {
                var today = Day;
                return _days.Where(entry => counts(entry.Key, today)).Aggregate(default(DataAmount), static (sum, entry) => sum + entry.Value);
            }
        }

        /// <summary>Adds to what the file says now, because another viewer may have written to it.</summary>
        private void Save()
        {
            _savedAt = _clock.GetTimestamp();
            if (_unsaved.Total == 0)
            {
                return;
            }

            try
            {
                var days = Read(_path);
                days[Day] = days.GetValueOrDefault(Day) + _unsaved;
                foreach (var old in days.Keys.Where(day => day < Day.AddDays(-KeptDays)).ToArray())
                {
                    days.Remove(old);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var temporary = $"{_path}.{Environment.ProcessId}.tmp";
                File.WriteAllText(temporary, JsonSerializer.Serialize(days.ToDictionary(
                    static entry => entry.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    static entry => new[] { entry.Value.In, entry.Value.Out })));
                File.Move(temporary, _path, overwrite: true);
                _days = days;
                _unsaved = default;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Tried again with the next numbers
                DiagnosticsHub.Record("data-use", "The data use could not be saved.", new { error = exception.Message });
            }
        }

        private static SortedDictionary<DateOnly, DataAmount> Read(string path)
        {
            var days = new SortedDictionary<DateOnly, DataAmount>();
            try
            {
                if (File.Exists(path))
                {
                    foreach (var (text, bytes) in JsonSerializer.Deserialize<Dictionary<string, long[]>>(File.ReadAllText(path)) ?? [])
                    {
                        if (bytes is [>= 0, >= 0] && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                        {
                            days[day] = new DataAmount(bytes[0], bytes[1]);
                        }
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                DiagnosticsHub.Record("data-use", "The data use could not be read.", new { error = exception.Message });
            }

            return days;
        }

        public void Dispose()
        {
            _counters?.Dispose();
            lock (_gate)
            {
                Save();
            }
        }

        /// <summary>The System.Net.Sockets counters. They count only while somebody listens, so this starts with the program.</summary>
        private sealed class SocketCounters(Action<DataAmount> note) : EventListener
        {
            private const string Seconds = "2";
            private long _in;
            private long _out;

            protected override void OnEventSourceCreated(EventSource source)
            {
                if (source.Name == "System.Net.Sockets")
                {
                    // The level leaves out the single events of every connection
                    EnableEvents(source, EventLevel.Critical, EventKeywords.None, new Dictionary<string, string?> { ["EventCounterIntervalSec"] = Seconds });
                }
            }

            protected override void OnEventWritten(EventWrittenEventArgs data)
            {
                if (data.EventName != "EventCounters" || data.Payload is not [IDictionary<string, object?> counter, ..] || counter["Name"] is not string name
                    || counter.TryGetValue("Mean", out var value) == false)
                {
                    return;
                }

                switch (name)
                {
                    case "bytes-received":
                        _in = Convert.ToInt64(value, CultureInfo.InvariantCulture);
                        break;
                    case "bytes-sent":
                        _out = Convert.ToInt64(value, CultureInfo.InvariantCulture);
                        break;
                    default:
                        return;
                }

                note(new DataAmount(_in, _out));
            }
        }
    }
}
