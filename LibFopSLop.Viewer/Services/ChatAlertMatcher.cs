using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>
    /// Finds the resident's alert texts in chat (TA1): each listed text matches anywhere, also inside a longer word, without
    /// regard to case.
    /// </summary>
    public sealed class ChatAlertMatcher
    {
        public static readonly ChatAlertMatcher Empty = new([]);

        private readonly string[] _texts;

        public ChatAlertMatcher(IEnumerable<string>? texts)
        {
            _texts = Clean(texts);
        }

        public bool IsEmpty => _texts.Length == 0;

        public IReadOnlyList<string> Texts => _texts;

        /// <summary>The list as it is kept: trimmed, without empty lines or repeats.</summary>
        public static string[] Clean(IEnumerable<string>? texts)
        {
            return (texts ?? [])
                .Where(text => string.IsNullOrWhiteSpace(text) == false)
                .Select(text => text.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        /// <summary>The matching stretches of <paramref name="text"/> in order, overlapping ones joined.</summary>
        public IReadOnlyList<(int Start, int End)> Find(string text)
        {
            if (_texts.Length == 0 || string.IsNullOrEmpty(text) == true)
            {
                return [];
            }

            List<(int Start, int End)>? found = null;
            foreach (var wanted in _texts)
            {
                var index = text.IndexOf(wanted, StringComparison.OrdinalIgnoreCase);
                while (index >= 0)
                {
                    found ??= [];
                    found.Add((index, index + wanted.Length));
                    index = text.IndexOf(wanted, index + 1, StringComparison.OrdinalIgnoreCase);
                }
            }

            if (found is null)
            {
                return [];
            }

            found.Sort();
            var joined = new List<(int Start, int End)> { found[0] };
            foreach (var (start, end) in found.Skip(1))
            {
                var last = joined[^1];
                if (start <= last.End)
                {
                    joined[^1] = (last.Start, Math.Max(last.End, end));
                }
                else
                {
                    joined.Add((start, end));
                }
            }

            return joined;
        }

        /// <summary>
        /// The first alert text a chat line shows, or null. Links are searched by the text they are drawn with, so an address
        /// hidden behind a name does not set off an alert nobody can see.
        /// </summary>
        public string? FindInMessage(string body, IReadOnlyList<SlUrlMatch> links, ISlUrlNameSource? names)
        {
            if (_texts.Length == 0)
            {
                return null;
            }

            var cursor = 0;
            foreach (var link in links)
            {
                if (FirstIn(body[cursor..link.Start]) is { } before)
                {
                    return before;
                }

                cursor = link.End;
                if ((FirstIn(SlUrlMatcher.ResolveLabel(link, names)) ?? FirstIn(link.Query)) is { } inside)
                {
                    return inside;
                }
            }

            return FirstIn(body[cursor..]);
        }

        public bool IsIn(string text) => FirstIn(text) is not null;

        private string? FirstIn(string text)
        {
            return text.Length == 0 ? null : _texts.FirstOrDefault(wanted => text.Contains(wanted, StringComparison.OrdinalIgnoreCase));
        }
    }
}
