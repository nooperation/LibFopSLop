using System.Text;

namespace LibFopSLop.Avalonia.Models
{
    /// <summary>Cuts a long line into messages the grid takes, between words where it can.</summary>
    public static class ChatParts
    {
        /// <summary>The most UTF-8 bytes in one message.</summary>
        public const int MaximumBytes = 1023;

        /// <summary>More than this is a text for a notecard, and would only trip other people's flood protection.</summary>
        public const int MaximumParts = 5;

        /// <summary>The parts in order; "/me" goes on in each of them.</summary>
        public static IReadOnlyList<string> Split(string text, int maximumBytes = MaximumBytes)
        {
            if (Encoding.UTF8.GetByteCount(text) <= maximumBytes)
            {
                return [text];
            }

            var emote = Emote.Is(text) ? "/me " : string.Empty;
            var parts = new List<string>();
            var rest = text.AsSpan();
            while (rest.IsEmpty == false)
            {
                var prefix = parts.Count == 0 ? string.Empty : emote;
                var length = FittingLength(rest, maximumBytes - prefix.Length);
                var part = rest[..length].TrimEnd();
                if (part.IsEmpty == false)
                {
                    parts.Add(prefix + part.ToString());
                }

                rest = rest[length..].TrimStart();
            }

            return parts;
        }

        private static int FittingLength(ReadOnlySpan<char> text, int maximumBytes)
        {
            var bytes = 0;
            var index = 0;
            var lastSpace = 0;
            foreach (var rune in text.EnumerateRunes())
            {
                if (bytes + rune.Utf8SequenceLength > maximumBytes)
                {
                    // The word that does not fit moves on whole, unless it began with the part
                    return Rune.IsWhiteSpace(rune) || lastSpace == 0 ? index : lastSpace;
                }

                bytes += rune.Utf8SequenceLength;
                index += rune.Utf16SequenceLength;
                if (Rune.IsWhiteSpace(rune))
                {
                    lastSpace = index;
                }
            }

            return text.Length;
        }
    }
}
