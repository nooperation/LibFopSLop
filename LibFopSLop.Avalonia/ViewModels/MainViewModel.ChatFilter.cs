using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Leaves out chat lines that hold a text the user does not want to read (Preferences, Chat).</summary>
    public sealed partial class MainViewModel
    {
        private ChatAlertMatcher? _hiddenChat;

        /// <summary>How many lines were left out since the viewer started.</summary>
        public int HiddenChatLines { get; private set; }

        /// <summary>The texts changed; the next line reads them again.</summary>
        internal void ApplyChatFilter()
        {
            _hiddenChat = null;
        }

        /// <summary>
        /// Whether to leave the line out. Instant messages from people are never asked about: a line lost there would go unnoticed, and
        /// blocking the person says it more clearly.
        /// </summary>
        private bool IsHiddenChat(string text, string sender, bool fromObject)
        {
            _hiddenChat ??= new ChatAlertMatcher(_settings.HiddenChatTexts);
            if ((fromObject == false && _settings.HiddenChatObjectsOnly) || _hiddenChat.IsIn(text) == false)
            {
                return false;
            }

            HiddenChatLines++;
            DiagnosticsHub.Record("chat-filter", "Chat line hidden.", new { sender, fromObject, total = HiddenChatLines });
            return true;
        }
    }
}
