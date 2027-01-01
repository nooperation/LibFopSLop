using LibFopSLop.Avalonia.Models;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>The newest words of a chat, as a list of chats shows them: who said them, without what the viewer itself wrote there.</summary>
    public static class ChatPreview
    {
        private const string Self = "You";

        /// <param name="selfName">As it stands in the chat log.</param>
        /// <param name="withNames">Whether others are named: not where there is only one.</param>
        /// <returns>The line and the message it is of; null while nobody has said anything.</returns>
        public static (string Text, ChatMessage Message)? Of(IReadOnlyList<ChatMessage> messages, string selfName, bool withNames, ISlUrlNameSource? names)
        {
            ArgumentNullException.ThrowIfNull(messages);
            for (var index = messages.Count - 1; index >= 0; index--)
            {
                if (TextOf(messages[index], selfName, withNames, names) is { } text)
                {
                    return (text.ReplaceLineEndings(" "), messages[index]);
                }
            }

            return null;
        }

        private static string? TextOf(ChatMessage message, string selfName, bool withNames, ISlUrlNameSource? names)
        {
            if (message.IsHistory && message.SenderLabel.Length == 0)
            {
                // A written line of the log. What cannot be told apart may be the viewer's own
                if (LoggedChatLine.TryRead(message.Text, out var read) == false)
                {
                    return null;
                }

                var start = read.TextStart(message.Text);
                var words = MessageParts.Text(read.Text, message.Links.Select(link => link with { Start = link.Start - start }).Where(static link => link.Start >= 0), names);
                return Named(read.Sender == selfName, read.Sender, words);
            }

            if (message.SenderKind == ChatSenderKind.System)
            {
                return null;
            }

            var said = MessageParts.Text(message.MessageText, message.Links, names);
            // "Alex waves": the name belongs to the sentence
            return message.IsEmote ? message.SenderLabel + said : Named(message.IsOwn, message.SenderLabel, said);

            string Named(bool isOwn, string sender, string words) =>
                isOwn ? $"{Self}: {words}" : withNames && sender.Length > 0 ? $"{sender}: {words}" : words;
        }
    }
}
