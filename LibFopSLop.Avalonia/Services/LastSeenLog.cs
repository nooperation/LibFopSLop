using System.Globalization;
using System.Text.Json;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>When each friend was last online, as far as this viewer saw it. The grid does not say.</summary>
    public sealed class LastSeenLog
    {
        public const string FileName = "friends_seen.json";

        private readonly Dictionary<Guid, DateTimeOffset> _seen = [];

        public int Count => _seen.Count;

        public DateTimeOffset? Find(Guid agentId) => _seen.TryGetValue(agentId, out var when) ? when : null;

        /// <summary>Keeps the later of two times.</summary>
        public void Note(Guid agentId, DateTimeOffset when)
        {
            if (agentId != Guid.Empty && (_seen.TryGetValue(agentId, out var before) == false || before < when))
            {
                _seen[agentId] = when;
            }
        }

        public void Clear() => _seen.Clear();

        public string Write() => JsonSerializer.Serialize(_seen.ToDictionary(static entry => entry.Key.ToString("D"), static entry => entry.Value.ToUnixTimeSeconds()));

        /// <summary>Adds what a file holds; false when it is damaged.</summary>
        public bool Read(string json)
        {
            try
            {
                foreach (var (key, seconds) in JsonSerializer.Deserialize<Dictionary<string, long>>(json) ?? [])
                {
                    if (Guid.TryParse(key, out var id) && seconds > 0 && seconds < DateTimeOffset.MaxValue.ToUnixTimeSeconds())
                    {
                        Note(id, DateTimeOffset.FromUnixTimeSeconds(seconds));
                    }
                }

                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        /// <summary>"today at 14:05", "yesterday at 14:05", or the date.</summary>
        public static string Describe(DateTime when, DateTime now, CultureInfo culture)
        {
            var time = when.ToString("t", culture);
            return (now.Date - when.Date).Days switch
            {
                <= 0 => $"today at {time}",
                1 => $"yesterday at {time}",
                _ => when.ToString("d MMM yyyy", culture),
            };
        }
    }
}
