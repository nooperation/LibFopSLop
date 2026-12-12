namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// One avatar's nearby-chat bubble, mirroring LLVOAvatar's mChats/mTyping state: the recent
    /// utterances joined by newlines, when the newest one arrived, and whether the avatar is typing.
    /// </summary>
    public sealed record WorldAvatarChatBubble(string Text, DateTimeOffset UpdatedAt, bool Typing);

    /// <summary>
    /// Immutable id-to-bubble snapshot for the name-tag pass. Like the name-tag directory, the view
    /// model swaps the instance only when a bubble changes and keeps the previous instance otherwise,
    /// so the renderer only rebuilds textures on real edits.
    /// </summary>
    public sealed class WorldAvatarChatBubbleDirectory
    {
        public static WorldAvatarChatBubbleDirectory Empty { get; } = new(0, new Dictionary<Guid, WorldAvatarChatBubble>());

        private readonly Dictionary<Guid, WorldAvatarChatBubble> _bubbles;

        private WorldAvatarChatBubbleDirectory(long revision, Dictionary<Guid, WorldAvatarChatBubble> bubbles)
        {
            Revision = revision;
            _bubbles = bubbles;
        }

        public long Revision { get; }

        public int Count => _bubbles.Count;

        public bool TryGet(Guid avatarId, out WorldAvatarChatBubble bubble)
        {
            return _bubbles.TryGetValue(avatarId, out bubble!);
        }

        public static WorldAvatarChatBubbleDirectory Create(
            WorldAvatarChatBubbleDirectory? previous,
            IEnumerable<KeyValuePair<Guid, WorldAvatarChatBubble>> entries)
        {
            ArgumentNullException.ThrowIfNull(entries);
            var bubbles = new Dictionary<Guid, WorldAvatarChatBubble>();
            foreach (var pair in entries)
            {
                if (pair.Key != Guid.Empty && pair.Value.Text.Length > 0)
                {
                    bubbles[pair.Key] = pair.Value;
                }
            }

            if (previous is not null && SameBubbles(previous._bubbles, bubbles))
            {
                return previous;
            }

            return new WorldAvatarChatBubbleDirectory((previous?.Revision ?? 0) + 1, bubbles);
        }

        private static bool SameBubbles(
            Dictionary<Guid, WorldAvatarChatBubble> left,
            Dictionary<Guid, WorldAvatarChatBubble> right)
        {
            if (left.Count != right.Count)
            {
                return false;
            }

            foreach (var pair in left)
            {
                if (right.TryGetValue(pair.Key, out var other) == false || pair.Value.Equals(other) == false)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// Bounds and formatting for the chat bubble text, matching LLVOAvatar's constants:
    /// MAX_BUBBLE_CHAT_UTTERANCES 12, MAX_BUBBLE_CHAT_LENGTH DB_CHAT_MSG_STR_LEN (1023) and
    /// BUBBLE_CHAT_TIME = CHAT_FADE_TIME (8 s) * 3 = 24 s.
    /// </summary>
    public static class WorldAvatarChatBubbleText
    {
        public const int MaximumLines = 12;
        public const int MaximumCharacters = 1023;
        public const double BubbleChatSeconds = 24;
        public const double TypingSeconds = 4;

        /// <summary>Appends one utterance, dropping the oldest lines when the official bounds are exceeded.</summary>
        public static string Append(string? existing, string line)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                return existing ?? string.Empty;
            }

            var lines = string.IsNullOrEmpty(existing)
                ? new List<string>()
                : new List<string>(existing.Split('\n'));
            lines.Add(trimmed);
            while (lines.Count > MaximumLines)
            {
                lines.RemoveAt(0);
            }

            var joined = string.Join('\n', lines);
            while (joined.Length > MaximumCharacters && lines.Count > 1)
            {
                lines.RemoveAt(0);
                joined = string.Join('\n', lines);
            }

            return joined.Length > MaximumCharacters ? joined[..MaximumCharacters] : joined;
        }

        /// <summary>
        /// Formats one nearby-chat line the way the bubble shows it. The official styles whispers
        /// italic and shouts bold; a plain-text line gets the matching label instead.
        /// </summary>
        public static string FormatLine(string text, bool whisper, bool shout)
        {
            var line = text.Trim();
            if (whisper)
            {
                return "whispers: " + line;
            }

            if (shout)
            {
                return "shouts: " + line;
            }

            return line;
        }
    }
}
