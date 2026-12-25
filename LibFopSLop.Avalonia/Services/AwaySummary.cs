using LibFopSLop.Avalonia.ViewModels;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Counts what comes in while the user is away, to tell it in one line afterwards.</summary>
    public sealed class AwaySummary(DateTimeOffset since)
    {
        private const int MostNamed = 5;

        private readonly Dictionary<Guid, Entry> _chats = [];
        private int _nearbyLines;
        private int _nearbyMentions;

        public DateTimeOffset Since { get; } = since;

        public void Note(ConversationKind kind, Guid targetId, string title, bool isMention)
        {
            if (kind == ConversationKind.Nearby)
            {
                _nearbyLines++;
                _nearbyMentions += isMention ? 1 : 0;
                return;
            }

            if (_chats.TryGetValue(targetId, out var entry) == false)
            {
                _chats[targetId] = entry = new Entry(kind, targetId, title);
            }

            entry.Count++;
            entry.Mentions += isMention ? 1 : 0;
        }

        /// <summary>The line to show, or null when nothing came in. People and groups are links, so their names can be clicked.</summary>
        public string? Describe(DateTimeOffset now, int groupNotices, int groupInvitations, int payments)
        {
            // Messages to the user alone come first, then the chats in which they were named
            var chats = _chats.Values
                .OrderByDescending(static entry => entry.Kind == ConversationKind.Direct)
                .ThenByDescending(static entry => entry.Mentions)
                .ThenByDescending(static entry => entry.Count)
                .ToArray();
            var parts = chats.Take(MostNamed).Select(static entry => entry.Describe()).ToList();
            if (chats.Length > MostNamed)
            {
                parts.Add(Plural(chats.Length - MostNamed, "other chat"));
            }

            AddCount(parts, groupNotices, "group notice");
            AddCount(parts, groupInvitations, "group invitation");
            AddCount(parts, payments, "payment");
            if (_nearbyLines > 0)
            {
                parts.Add(Plural(_nearbyLines, "line") + " of nearby chat" + MentionText(_nearbyMentions));
            }

            return parts.Count == 0 ? null : $"While you were away for {DurationText(now - Since)}: {string.Join(", ", parts)}.";
        }

        internal static string DurationText(TimeSpan time)
        {
            var minutes = Math.Max(1, (int)Math.Round(time.TotalMinutes));
            return (minutes / 60, minutes % 60) switch
            {
                (0, var rest) => Plural(rest, "minute"),
                (var hours, 0) => Plural(hours, "hour"),
                var (hours, rest) => $"{Plural(hours, "hour")} and {Plural(rest, "minute")}",
            };
        }

        private static void AddCount(List<string> parts, int count, string what)
        {
            if (count > 0)
            {
                parts.Add(Plural(count, what));
            }
        }

        private static string Plural(int count, string what) => $"{count} {what}{(count == 1 ? string.Empty : "s")}";

        private static string MentionText(int mentions) => mentions == 0 ? string.Empty : $" ({mentions} with your name)";

        private sealed class Entry(ConversationKind kind, Guid targetId, string title)
        {
            public ConversationKind Kind { get; } = kind;
            public int Count { get; set; }
            public int Mentions { get; set; }

            public string Describe()
            {
                return Kind switch
                {
                    ConversationKind.Direct => $"{Plural(Count, "message")} from secondlife:///app/agent/{targetId}/about",
                    ConversationKind.Group => $"{Plural(Count, "line")} in secondlife:///app/group/{targetId}/about{MentionText(Mentions)}",
                    _ => $"{Plural(Count, "line")} in {title}{MentionText(Mentions)}",
                };
            }
        }
    }
}
