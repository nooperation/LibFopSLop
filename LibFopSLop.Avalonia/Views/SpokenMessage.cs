using LibFopSLop.Avalonia.Models;

namespace LibFopSLop.Avalonia.Views
{
    /// <summary>What a screen reader says for a message that is read with the arrow keys.</summary>
    public static class SpokenMessage
    {
        /// <summary>A link in the text of the message, and what the transcript shows for it.</summary>
        public readonly record struct Link(int Start, int End, string Label, bool HasWarning);

        /// <summary>The message as it is announced, but with the names of its links instead of their addresses, and with their warnings.</summary>
        public static string Of(ChatMessage message, IReadOnlyList<Link> links, string dividers)
        {
            var spoken = message.MessageText;
            foreach (var link in links.OrderByDescending(static link => link.Start))
            {
                if (link.Start >= 0 && link.End <= spoken.Length && link.Start < link.End)
                {
                    spoken = spoken[..link.Start] + link.Label + (link.HasWarning ? " (careful, suspicious link)" : string.Empty) + spoken[link.End..];
                }
            }

            var text = message.MessageText.Length == 0 ? message.AccessibleText : message.AccessibleText.Replace(message.MessageText, spoken, StringComparison.Ordinal);
            return dividers.Length == 0 ? text : $"{dividers}. {text}";
        }

        public static string Help(int links, bool isFirst)
        {
            var menu = links switch
            {
                0 => string.Empty,
                1 => "Has a link, Enter shows it.",
                _ => $"Has {links} links, Enter shows them.",
            };
            return isFirst ? $"{menu} Up and Down read other messages, Enter shows what can be done with one.".Trim() : menu;
        }
    }
}
