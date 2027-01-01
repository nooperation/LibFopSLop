using System.Globalization;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>A saved line taken apart: who said what. Without a sender it is an emote or a line of the viewer, as it was written.</summary>
    public sealed record SavedMessage(string Chat, DateTime Time, string Sender, string Text, bool IsFromViewer)
    {
        /// <summary>As a screen reader says it.</summary>
        public override string ToString() => Sender.Length > 0 ? $"{Time.ToString("t", CultureInfo.CurrentCulture)}, {Sender}: {Text}" : Text;
    }

    public sealed record SavedMessageFinds(IReadOnlyList<SavedMessage> Messages, bool HasMore);

    /// <summary>
    /// The saved chats as messages and not as lines of files, for a screen that shows them like a chat. All of it reads the
    /// disk; call it off the UI thread.
    /// </summary>
    public static class SavedMessages
    {
        /// <summary>The newest messages with these words in them (<see cref="TextFind"/>), over all chats. What the viewer itself wrote is left out.</summary>
        public static SavedMessageFinds Find(string folder, string wanted, int most, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(folder);
            ArgumentException.ThrowIfNullOrWhiteSpace(wanted);
            var found = new List<SavedMessage>();
            foreach (var day in Files(folder).GroupBy(static file => file.Day).OrderByDescending(static day => day.Key))
            {
                if (found.Count > most)
                {
                    break;
                }

                var ofDay = new List<SavedMessage>();
                foreach (var file in day)
                {
                    token.ThrowIfCancellationRequested();
                    ofDay.AddRange(Read(file.Path, file.Title, file.Day).Where(message => message.IsFromViewer == false && TextFind.Has(message.Text, wanted)));
                }

                // Said in the same second, the later line comes first too
                ofDay.Reverse();
                found.AddRange(ofDay.OrderByDescending(static message => message.Time));
            }

            return found.Count > most ? new SavedMessageFinds(found[..most], true) : new SavedMessageFinds(found, false);
        }

        /// <summary>The days a chat was saved on, the first one first, whatever name it was saved under.</summary>
        public static IReadOnlyList<DateOnly> DaysOf(string folder, string chat)
        {
            var key = ChatLogNames.Key(chat);
            return [.. Files(folder).Where(file => ChatLogNames.Key(file.Title) == key).Select(static file => file.Day).Distinct().Order()];
        }

        /// <summary>A day of a chat in order; of a very long one the end.</summary>
        public static IReadOnlyList<SavedMessage> ReadDay(string folder, string chat, DateOnly day)
        {
            var key = ChatLogNames.Key(chat);
            SavedMessage[] messages = [.. Files(folder)
                .Where(file => file.Day == day && ChatLogNames.Key(file.Title) == key)
                .SelectMany(static file => Read(file.Path, file.Title, file.Day))
                .OrderBy(static message => message.Time)];
            return messages.Length > ChatLogLibrary.MaximumLines ? messages[^ChatLogLibrary.MaximumLines..] : messages;
        }

        private static IEnumerable<(string Path, string Title, DateOnly Day)> Files(string folder)
        {
            if (Directory.Exists(folder) == false)
            {
                yield break;
            }

            foreach (var path in Directory.EnumerateFiles(folder, "*.log"))
            {
                if (ChatLogSearch.TryParseName(Path.GetFileName(path), out var day, out var title))
                {
                    yield return (path, title, day);
                }
            }
        }

        private static List<SavedMessage> Read(string path, string chat, DateOnly day)
        {
            var messages = new List<SavedMessage>();
            try
            {
                foreach (var line in ChatLogSearch.ReadLines(path))
                {
                    if (ChatLogLibrary.TryReadTime(line, out var time, out var words))
                    {
                        messages.Add(LoggedChatLine.TryRead(words, out var said)
                            ? new SavedMessage(chat, time, said.Sender, said.Text, false)
                            : new SavedMessage(chat, time, string.Empty, words, LoggedChatLine.IsFromViewer(words)));
                    }
                    else if (messages.Count > 0)
                    {
                        // The next line of a message with several
                        messages[^1] = messages[^1] with { Text = $"{messages[^1].Text}\n{line}" };
                    }
                    else if (line.Length > 0)
                    {
                        messages.Add(new SavedMessage(chat, day.ToDateTime(TimeOnly.MinValue), string.Empty, line, false));
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Removed or held by another program since the folder was listed
            }

            return messages;
        }
    }
}
