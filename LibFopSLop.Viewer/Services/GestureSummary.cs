using LibFopSLop.Client;
using LibFopSLop.Protocol;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>What a gesture does, in a few words, so that nobody says something aloud without having meant to.</summary>
    public static class GestureSummary
    {
        private const int LongestQuote = 60;

        public static string Of(IReadOnlyList<GestureStep> steps)
        {
            ArgumentNullException.ThrowIfNull(steps);
            var parts = new List<string>();
            var said = steps.OfType<GestureChatStep>().Select(static step => SaidAloud(step.ChatText)).Where(static text => text.Length > 0).ToArray();
            if (said.Length > 0)
            {
                var first = said[0].Length > LongestQuote ? said[0][..LongestQuote].TrimEnd() + "…" : said[0];
                parts.Add($"Says “{first}”{(said.Length > 1 ? " and more" : string.Empty)}");
            }

            if (steps.OfType<GestureAnimationStep>().Any(static step => (step.Flags & GestureClient.AnimFlagStop) == 0))
            {
                parts.Add("Moves");
            }

            if (steps.Any(static step => step is GestureSoundStep))
            {
                parts.Add("Plays a sound");
            }

            if (parts.Count == 0 && steps.Any(static step => step is GestureChatStep))
            {
                parts.Add("Tells an object what to do");
            }

            return string.Join(" · ", parts);
        }

        /// <summary>Empty for a line on another channel: that is for objects, and nobody hears it.</summary>
        private static string SaidAloud(string text)
        {
            var last = 0;
            var words = ChatChannelParser.Strip(text.Trim(), ref last, out var channel);
            return channel == 0 ? words.ReplaceLineEndings(" ") : string.Empty;
        }
    }
}
