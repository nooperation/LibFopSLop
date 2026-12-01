using System.Diagnostics;
using LibFopSLop.Avalonia.Models;

namespace LibFopSLop.Avalonia.Services
{
    /// <summary>Optional per-conversation text logs written when the user enables logging.</summary>
    public static class ChatLogService
    {
        private static readonly Lock Gate = new();

        public static void Append(ViewerSettings settings, string conversationTitle, ChatMessage message)
        {
            if (settings.LogChat == false)
            {
                return;
            }

            var folder = settings.ResolvedChatLogDirectory;
            var safeTitle = Sanitize(conversationTitle);
            var path = Path.Combine(folder, $"{DateTime.Now:yyyy-MM-dd} - {safeTitle}.log");
            var line = $"{message.Timestamp.ToLocalTime():yyyy-MM-dd HH:mm:ss} {message.CopyText}{Environment.NewLine}";
            _ = Task.Run(() =>
            {
                try
                {
                    lock (Gate)
                    {
                        Directory.CreateDirectory(folder);
                        File.AppendAllText(path, line);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    Debug.WriteLine($"Chat log write failed: {exception}");
                }
            });
        }

        private static string Sanitize(string title)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var characters = title.Trim().Select(character => invalid.Contains(character) ? '_' : character).ToArray();
            var value = new string(characters);
            if (value.Length == 0)
            {
                return "conversation";
            }

            return value.Length <= 80 ? value : value[..80];
        }
    }
}
