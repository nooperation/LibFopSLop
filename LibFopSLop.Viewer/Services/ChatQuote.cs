namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A line somebody wrote, to answer it: "&gt; Name: what they wrote" on a line of its own.</summary>
    public static class ChatQuote
    {
        /// <summary>A reminder of what is meant, not a copy.</summary>
        public const int Longest = 200;

        public static string Of(string name, string text)
        {
            var line = string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            if (line.Length > Longest)
            {
                var end = char.IsHighSurrogate(line[Longest - 1]) ? Longest - 1 : Longest;
                line = line[..end].TrimEnd() + "…";
            }

            // "/me waves" is written without the colon, as it is shown
            var isDoing = line.StartsWith("/me ", StringComparison.OrdinalIgnoreCase) || line.StartsWith("/me'", StringComparison.OrdinalIgnoreCase);
            return isDoing ? $"> {name}{line[3..]}" : $"> {name}: {line}";
        }

        /// <summary>The box with the quote above what was typed already.</summary>
        public static string Before(string typed, string quote) => $"{quote}\n{typed}";
    }
}
