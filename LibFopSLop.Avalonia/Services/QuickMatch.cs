using System;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Scores how well a few typed letters name something, for the quick switcher.</summary>
    public static class QuickMatch
    {
        private const int WholeText = 1000;
        private const int Prefix = 800;
        internal const int WordStart = 600;
        private const int Inside = 400;
        internal const int Initials = 300;
        private const int Scattered = 100;

        /// <summary>
        /// Higher is better, 0 is no match. In order: the whole text, its start, the start of a word, anywhere inside, the
        /// first letters of its words, and last the letters in order with gaps. Shorter texts win ties.
        /// </summary>
        public static int Score(string query, string text)
        {
            ArgumentNullException.ThrowIfNull(query);
            ArgumentNullException.ThrowIfNull(text);
            var typed = query.Trim();
            if (typed.Length == 0 || text.Length == 0)
            {
                return 0;
            }

            var shortness = Math.Max(0, 90 - text.Length);
            if (string.Equals(typed, text, StringComparison.CurrentCultureIgnoreCase))
            {
                return WholeText + shortness;
            }

            var at = text.IndexOf(typed, StringComparison.CurrentCultureIgnoreCase);
            if (at == 0)
            {
                return Prefix + shortness;
            }

            if (at > 0)
            {
                return StartsWord(text, at) || FindWordStart(text, typed, at) ? WordStart + shortness : Inside + shortness;
            }

            if (MatchesInOrder(typed, text, wordStartsOnly: true))
            {
                return Initials + shortness;
            }

            // Letters with gaps say little about a long text when only two were typed
            return typed.Length > 2 && MatchesInOrder(typed, text, wordStartsOnly: false) ? Scattered + shortness : 0;
        }

        private static bool FindWordStart(string text, string typed, int from)
        {
            for (var at = from; at >= 0; at = text.IndexOf(typed, at + 1, StringComparison.CurrentCultureIgnoreCase))
            {
                if (StartsWord(text, at))
                {
                    return true;
                }

                if (at + 1 >= text.Length)
                {
                    break;
                }
            }

            return false;
        }

        private static bool StartsWord(string text, int at)
        {
            return at == 0 || char.IsLetterOrDigit(text[at - 1]) == false;
        }

        private static bool MatchesInOrder(string typed, string text, bool wordStartsOnly)
        {
            var next = 0;
            for (var at = 0; at < text.Length && next < typed.Length; at++)
            {
                if ((wordStartsOnly == false || StartsWord(text, at))
                    && char.ToUpperInvariant(text[at]) == char.ToUpperInvariant(typed[next]))
                {
                    next++;
                }
            }

            return next == typed.Length;
        }
    }
}
