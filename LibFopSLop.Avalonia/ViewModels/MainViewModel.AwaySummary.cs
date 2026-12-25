using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>Tells what came in while the user was away (<see cref="AwaySummary"/>).</summary>
    public sealed partial class MainViewModel
    {
        private AwaySummary? _awaySummary;

        private void NoteWhileAway(ConversationViewModel conversation, bool isMention)
        {
            _awaySummary?.Note(conversation.Kind, conversation.TargetId, conversation.Title, isMention);
        }

        private void SummarizeAway(bool away)
        {
            var summary = _awaySummary;
            _awaySummary = away ? new AwaySummary(DateTimeOffset.Now) : null;
            if (away || summary is null || _settings.TellsWhatCameWhileAway == false)
            {
                return;
            }

            int Since(IEnumerable<NotificationHistoryEntry> entries) => entries.Count(entry => entry.ReceivedAt >= summary.Since);
            var text = summary.Describe(
                DateTimeOffset.Now,
                Since(Notifications.GroupNotices),
                Since(Notifications.GroupInvitations),
                Since(Notifications.Transactions));
            DiagnosticsHub.Record("away-summary", text ?? "Nothing came in.");
            if (text is not null)
            {
                AddSystemMessage(text, Models.ChatMessageKind.System);
            }
        }
    }
}
