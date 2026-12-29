using System.Globalization;
using System.Text;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Somebody who was in the same region as the user.</summary>
    /// <param name="Stayed">How long in all, over every visit.</param>
    /// <param name="Nearest">The shortest distance to the user, or null when it was never known.</param>
    public sealed record Visitor(Guid AgentId, string Name, string Region, DateTimeOffset First, DateTimeOffset Last, TimeSpan Stayed, int Visits, double? Nearest, bool IsHere, bool IsThisRegion);

    /// <summary>
    /// Who was in the regions the user was in since signing in, and for how long. The time counts only while the user is there to see
    /// it. Kept in memory; nothing is written unless the user saves the list.
    /// </summary>
    public sealed class VisitorLog
    {
        /// <summary>Somebody who is back within this time, after a relog for example, never left.</summary>
        internal static readonly TimeSpan SameVisit = TimeSpan.FromMinutes(2);

        /// <summary>A longer pause between two looks was not watched, and does not count.</summary>
        internal static readonly TimeSpan LongestStep = TimeSpan.FromSeconds(30);

        internal const int Most = 5000;

        private readonly Dictionary<(ulong Region, Guid Agent), Entry> _entries = [];
        private readonly Dictionary<ulong, string> _regionNames = [];
        private ulong _region;
        private DateTimeOffset _lastLook;

        public readonly record struct Person(Guid Id, string Name, double? Distance);

        public int Count => _entries.Count;

        /// <summary>Takes in who is in the region now.</summary>
        public void Look(DateTimeOffset now, ulong region, string regionName, IEnumerable<Person> people)
        {
            if (region == 0)
            {
                return;
            }

            var step = now - _lastLook;
            var isWatched = region == _region && step > TimeSpan.Zero && step <= LongestStep;
            var before = _lastLook;
            _region = region;
            _lastLook = now;
            // Just after a teleport the name can still be that of the region before; the next look puts it right
            if (regionName.Length > 0)
            {
                _regionNames[region] = regionName;
            }

            foreach (var person in people)
            {
                if (_entries.TryGetValue((region, person.Id), out var entry) == false)
                {
                    if (_entries.Count >= Most)
                    {
                        DropOldest();
                    }

                    entry = new Entry { First = now, Visits = 1 };
                    _entries[(region, person.Id)] = entry;
                }
                else if (isWatched && entry.Last == before)
                {
                    entry.Stayed += step;
                }
                else if (now - entry.Last > SameVisit)
                {
                    entry.Visits++;
                }

                entry.Last = now;
                entry.Name = person.Name.Length > 0 ? person.Name : entry.Name;
                if (person.Distance is { } distance && (entry.Nearest is null || distance < entry.Nearest))
                {
                    entry.Nearest = distance;
                }
            }
        }

        /// <summary>Those who are here first, then whoever left last.</summary>
        public IReadOnlyList<Visitor> List()
        {
            return [.. _entries
                .Select(pair => new Visitor(pair.Key.Agent, pair.Value.Name, _regionNames.GetValueOrDefault(pair.Key.Region, string.Empty), pair.Value.First, pair.Value.Last, pair.Value.Stayed, pair.Value.Visits, pair.Value.Nearest,
                    pair.Key.Region == _region && pair.Value.Last == _lastLook, pair.Key.Region == _region))
                .OrderByDescending(static visitor => visitor.IsHere)
                .ThenByDescending(static visitor => visitor.IsHere ? visitor.First : visitor.Last)
                .ThenBy(static visitor => visitor.Name, StringComparer.CurrentCultureIgnoreCase)];
        }

        public void Clear()
        {
            _entries.Clear();
            _regionNames.Clear();
            _region = 0;
            _lastLook = default;
        }

        private void DropOldest()
        {
            foreach (var key in _entries.OrderBy(static pair => pair.Value.Last).Take(Most / 10).Select(static pair => pair.Key).ToArray())
            {
                _entries.Remove(key);
            }
        }

        public static string Describe(Visitor visitor, bool use24Hours, bool withRegion)
        {
            string Clock(DateTimeOffset time) => time.ToLocalTime().ToString(use24Hours ? "HH:mm" : "h:mm tt", CultureInfo.CurrentCulture);
            var stayed = visitor.Stayed < TimeSpan.FromMinutes(1) ? "less than a minute" : GridClock.Duration(visitor.Stayed);
            var parts = new List<string>
            {
                visitor.IsHere ? $"Here since {Clock(visitor.First)}, seen for {stayed}" : $"Last seen {Clock(visitor.Last)}, for {stayed}",
            };
            if (visitor.Visits > 1)
            {
                parts.Add($"{visitor.Visits} visits");
            }

            if (visitor.Nearest is { } nearest)
            {
                parts.Add($"nearest {nearest:0} m");
            }

            if (withRegion && visitor.Region.Length > 0)
            {
                parts.Add(visitor.Region);
            }

            return string.Join(" · ", parts);
        }

        public static string ToCsv(IEnumerable<Visitor> visitors)
        {
            var text = new StringBuilder();
            text.AppendLine("name,id,region,first_seen,last_seen,minutes,visits,nearest_m");
            foreach (var visitor in visitors)
            {
                text.AppendLine(string.Join(',',
                    Quote(visitor.Name),
                    visitor.AgentId,
                    Quote(visitor.Region),
                    Stamp(visitor.First),
                    Stamp(visitor.Last),
                    visitor.Stayed.TotalMinutes.ToString("0.#", CultureInfo.InvariantCulture),
                    visitor.Visits,
                    visitor.Nearest?.ToString("0", CultureInfo.InvariantCulture)));
            }

            return text.ToString();
        }

        private static string Stamp(DateTimeOffset time) => time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        // A name that begins like a formula would be run by a spreadsheet
        private static string Quote(string value)
        {
            var safe = value.Length > 0 && value[0] is '=' or '+' or '-' or '@' ? "'" + value : value;
            return $"\"{safe.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        }

        private sealed class Entry
        {
            public string Name { get; set; } = string.Empty;
            public DateTimeOffset First { get; init; }
            public DateTimeOffset Last { get; set; }
            public TimeSpan Stayed { get; set; }
            public int Visits { get; set; }
            public double? Nearest { get; set; }
        }
    }
}
