namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Where a phrase is in a text: the first line that holds it, and in how many lines it is.</summary>
    public sealed record TextMatch(int Line, string Preview, int Lines)
    {
        private const int PreviewLength = 140;
        private const int PreviewLead = 40;

        public override string ToString() => $"Line {Line}: {Preview}{(Lines > 1 ? $" ({Lines} lines)" : string.Empty)}";

        /// <summary>Looks for the phrase as it is written, but for upper and lower case. Null when it is not there.</summary>
        public static TextMatch? Find(string text, string phrase)
        {
            if (phrase.Length == 0)
            {
                return null;
            }

            var number = 0;
            var first = 0;
            var lines = 0;
            var preview = string.Empty;
            foreach (var line in text.AsSpan().EnumerateLines())
            {
                number++;
                var at = line.IndexOf(phrase, StringComparison.OrdinalIgnoreCase);
                if (at < 0)
                {
                    continue;
                }

                if (lines++ == 0)
                {
                    first = number;
                    preview = Shorten(line, at);
                }
            }

            return lines == 0 ? null : new TextMatch(first, preview, lines);
        }

        private static string Shorten(ReadOnlySpan<char> line, int at)
        {
            var start = line.Length <= PreviewLength ? 0 : Math.Max(0, at - PreviewLead);
            var piece = line[start..Math.Min(line.Length, start + PreviewLength)];
            return $"{(start > 0 ? "…" : string.Empty)}{piece.Trim()}{(start + piece.Length < line.Length ? "…" : string.Empty)}";
        }
    }
}
