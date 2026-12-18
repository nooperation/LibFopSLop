using System.Globalization;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>MEAN_* collision types (mean_collision_data.h:36-45).</summary>
    public enum MeanCollisionType : byte
    {
        Invalid = 0,
        Bump = 1,
        PushObject = 2,
        SelectedObjectCollide = 3,
        ScriptedObjectCollide = 4,
        PhysicalObjectCollide = 5,
    }

    /// <summary>One "Bumps, pushes and hits" row (LLMeanCollisionData).</summary>
    public sealed class MeanCollisionEntry(Guid perpetrator, MeanCollisionType type, uint time, float magnitude)
    {
        public Guid Perpetrator { get; } = perpetrator;
        public MeanCollisionType Type { get; } = type;
        public uint Time { get; internal set; } = time;
        public float Magnitude { get; internal set; } = magnitude;

        /// <summary>The resolved resident name; rows without one are not listed (LLFloaterBump::add).</summary>
        public string Name { get; internal set; } = string.Empty;
    }

    /// <summary>
    /// The session's collision list (<c>gMeanCollisionList</c>, process_mean_collision_alert_message,
    /// llviewermessage.cpp:5434-5490): a repeat by the same resident with the same type updates that row's time and
    /// magnitude in place; a new pair goes to the front; the list keeps 20 rows (<c>mean_name_callback</c>, :5414).
    /// UI-thread owned.
    /// </summary>
    public sealed class CollisionHistory
    {
        public const int MaximumRows = 20;
        private readonly List<MeanCollisionEntry> _entries = [];

        /// <summary>Bumped on every change, so windows rebuild only when something changed.</summary>
        public long Revision { get; private set; }

        public int Count => _entries.Count;

        public IReadOnlyList<MeanCollisionEntry> Entries => _entries;

        /// <summary>Applies one collision; returns the entry when it is new (its name still needs resolving).</summary>
        public MeanCollisionEntry? Add(Guid perpetrator, MeanCollisionType type, uint time, float magnitude)
        {
            Revision++;
            foreach (var entry in _entries)
            {
                if (entry.Perpetrator == perpetrator && entry.Type == type)
                {
                    entry.Time = time;
                    entry.Magnitude = magnitude;
                    return null;
                }
            }

            var added = new MeanCollisionEntry(perpetrator, type, time, magnitude);
            _entries.Insert(0, added);
            if (_entries.Count > MaximumRows)
            {
                _entries.RemoveRange(MaximumRows, _entries.Count - MaximumRows);
            }

            return added;
        }

        /// <summary>Applies a resolved name to every row of that resident.</summary>
        public void SetName(Guid perpetrator, string name)
        {
            foreach (var entry in _entries)
            {
                if (entry.Perpetrator == perpetrator && entry.Name != name)
                {
                    entry.Name = name;
                    Revision++;
                }
            }
        }

        public void Clear()
        {
            if (_entries.Count > 0)
            {
                _entries.Clear();
                Revision++;
            }
        }

        /// <summary>floater_bumps.xml strings: "[TIME]  [NAME] bumped you" and the other actions; null for unknown types.</summary>
        public static string? Describe(MeanCollisionEntry entry)
        {
            var action = entry.Type switch
            {
                MeanCollisionType.Bump => "bumped you",
                MeanCollisionType.PushObject => "pushed you with a script",
                MeanCollisionType.SelectedObjectCollide => "hit you with an object",
                MeanCollisionType.ScriptedObjectCollide => "hit you with a scripted object",
                MeanCollisionType.PhysicalObjectCollide => "hit you with a physical object",
                _ => null,
            };
            return action is null ? null : $"[{FormatSlt(entry.Time)}]  {entry.Name} {action}";
        }

        /// <summary>The timeStr "[hour:min:second]" in Second Life time (US Pacific).</summary>
        public static string FormatSlt(uint unixSeconds)
        {
            var utc = DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
            var slt = s_pacific is null ? utc.ToOffset(TimeSpan.FromHours(-8)) : TimeZoneInfo.ConvertTime(utc, s_pacific);
            return slt.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        }

        private static readonly TimeZoneInfo? s_pacific = FindPacific();

        private static TimeZoneInfo? FindPacific()
        {
            foreach (var id in new[] { "America/Los_Angeles", "Pacific Standard Time" })
            {
                if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone))
                {
                    return zone;
                }
            }

            return null;
        }
    }
}
