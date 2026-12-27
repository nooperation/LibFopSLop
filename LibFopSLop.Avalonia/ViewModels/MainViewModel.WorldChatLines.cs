using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>New chat lines shown for a moment over the world view, where the transcript cannot be seen.</summary>
    public sealed partial class MainViewModel
    {
        private readonly WorldChatLineList _worldChatLines = new();
        private DispatcherTimer? _worldChatLineTimer;

        public ObservableCollection<WorldChatLine> WorldChatLines => _worldChatLines.Lines;

        private static TimeSpan WorldChatLineClock => Stopwatch.GetElapsedTime(0);

        private void ShowOverWorld(ConversationViewModel conversation, ChatMessage message)
        {
            // Do Not Disturb holds the toasts back too (LLFloaterIMNearbyChatHandler::processChat); a chat in its own window can be seen
            if (IsDoNotDisturb == true
                || conversation.IsReadInOwnWindow == true
                || (conversation.Kind == ConversationKind.Group && message.IsOwn == false && IsGroupQuiet(conversation.TargetId))
                || WorldChatLineList.Wants(_settings.WorldChatLines, conversation.Kind, message, _settings.WorldUseChatBubbles) == false)
            {
                return;
            }

            _worldChatLines.Add(message, WorldChatLineClock, _settings.JoinRepeatedChat, _selfId);
            _worldChatLineTimer ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, OnWorldChatLineTick);
            _worldChatLineTimer.Start();
        }

        private void OnWorldChatLineTick(object? sender, EventArgs e)
        {
            _worldChatLines.Update(WorldChatLineClock);
            if (_worldChatLines.Lines.Count == 0)
            {
                _worldChatLineTimer?.Stop();
            }
        }

        private void ApplyWorldChatLines()
        {
            if (_settings.WorldChatLines == WorldChatLineChoice.None)
            {
                _worldChatLines.Lines.Clear();
            }
        }
    }
}
