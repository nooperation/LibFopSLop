using System.Text.Json;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Chat messages the user keeps to find again, in the account's folder.</summary>
    public sealed partial class MainViewModel
    {
        private readonly KeptMessages _keptMessages = new();
        private string? _keptMessagesPath;

        /// <summary>Raised on the UI thread when the list changed.</summary>
        public event EventHandler? KeptMessagesChanged;

        public int KeptMessageCount => _keptMessages.Count;

        public IReadOnlyList<KeptMessage> FindKeptMessages(string? search) => _keptMessages.Find(search);

        /// <summary>The name to show; <c>@shownames</c> hides it like everywhere else.</summary>
        public string KeptMessageSender(KeptMessage message) => RlvHidesName(message.SenderId) ? "Someone" : message.Sender;

        public bool IsKept(ConversationViewModel conversation, ChatMessage message) => _keptMessages.Contains(ToKept(conversation, message));

        public void SetKept(ConversationViewModel conversation, ChatMessage message, bool isKept)
        {
            var kept = ToKept(conversation, message);
            if (isKept ? _keptMessages.Add(kept) : _keptMessages.Remove(kept))
            {
                SaveKeptMessages(isKept ? "Message kept. View, Kept messages shows it." : "Message no longer kept.");
            }
        }

        public void RemoveKeptMessages(IEnumerable<KeptMessage> messages)
        {
            if (messages.Count(_keptMessages.Remove) > 0)
            {
                SaveKeptMessages("No longer kept.");
            }
        }

        private static KeptMessage ToKept(ConversationViewModel conversation, ChatMessage message) =>
            new(message.Timestamp, conversation.Title, message.ProfileAgentId, message.SenderLabel, message.Text);

        private void SaveKeptMessages(string announcement)
        {
            try
            {
                if (_keptMessagesPath is { } path)
                {
                    _keptMessages.Save(path);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                announcement = $"The kept messages could not be saved: {exception.Message}";
            }

            Announcer.Announce(announcement, AnnouncementPriority.Polite);
            DiagnosticsHub.Record("kept-messages", announcement, new { count = _keptMessages.Count });
            KeptMessagesChanged?.Invoke(this, EventArgs.Empty);
        }

        private void LoadKeptMessages()
        {
            var path = Path.Combine(ViewerPaths.AccountDirectory(_settings.PathAccountName), KeptMessages.FileName);
            try
            {
                _keptMessages.Load(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                // The next kept message writes a new list; the one that could not be read stays beside it
                DiagnosticsHub.Record("kept-messages", "The kept messages could not be read.", new { error = exception.Message });
                TryPutAside(path);
            }

            _keptMessagesPath = path;
            KeptMessagesChanged?.Invoke(this, EventArgs.Empty);
        }

        private static void TryPutAside(string path)
        {
            try
            {
                File.Copy(path, path + ".damaged", overwrite: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                DiagnosticsHub.Record("kept-messages", "The unreadable list could not be copied.", new { error = exception.Message });
            }
        }

        private void ForgetKeptMessages()
        {
            _keptMessagesPath = null;
            _keptMessages.Clear();
            KeptMessagesChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
