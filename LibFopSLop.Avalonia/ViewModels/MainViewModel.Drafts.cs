using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Keeps what was typed and not sent for the next session (KeepDrafts). Written two seconds after the typing pauses, so
    /// that little is lost when the viewer ends unexpectedly. Nothing is kept while the preference is off.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private static readonly TimeSpan DraftPause = TimeSpan.FromSeconds(2);
        private long? _draftChangedAt;

        private void NoteDraftChanged()
        {
            if (_settings.KeepDrafts)
            {
                _draftChangedAt = Environment.TickCount64;
            }
        }

        private void TickDrafts()
        {
            if (_draftChangedAt is { } changed && Environment.TickCount64 - changed >= DraftPause.TotalMilliseconds)
            {
                StoreDrafts();
            }
        }

        private void StoreDrafts()
        {
            if (_draftChangedAt is null || _selfId == Guid.Empty)
            {
                return;
            }

            _draftChangedAt = null;
            if (_settings.KeepDrafts == false)
            {
                return;
            }

            var open = new Dictionary<Guid, string>();
            foreach (var conversation in Conversations.Where(CanKeepDraft))
            {
                open[DraftTarget(conversation)] = conversation == SelectedConversation ? InputText : conversation.Draft;
            }

            var drafts = ChatDraftList.Update(_settings.ChatDrafts, _selfId, open);
            if (drafts.SequenceEqual(_settings.ChatDrafts))
            {
                return;
            }

            _settings.ChatDrafts = drafts;
            _settings.Save();
            DiagnosticsHub.Record("drafts", "Drafts kept.", new { count = drafts.Count(draft => draft.AccountId == _selfId) });
        }

        /// <summary>Puts the kept text in a chat that opens, unless something is typed there.</summary>
        private void RestoreDraft(ConversationViewModel conversation)
        {
            if (_settings.KeepDrafts == false || _selfId == Guid.Empty || CanKeepDraft(conversation) == false)
            {
                return;
            }

            var target = DraftTarget(conversation);
            if (_settings.ChatDrafts.Find(draft => draft.AccountId == _selfId && draft.TargetId == target) is not { } kept)
            {
                return;
            }

            if (conversation == SelectedConversation)
            {
                if (InputText.Length == 0)
                {
                    SetInputWithoutTyping(kept.Text);
                }
            }
            else if (conversation.Draft.Length == 0)
            {
                conversation.Draft = kept.Text;
            }
        }

        private void RestoreDrafts()
        {
            foreach (var conversation in Conversations.ToArray())
            {
                RestoreDraft(conversation);
            }
        }

        private void ApplyKeepDrafts()
        {
            if (_settings.KeepDrafts)
            {
                NoteDraftChanged();
            }
            else if (_settings.ChatDrafts.Count > 0)
            {
                _settings.ChatDrafts = [];
                _settings.Save();
            }
        }

        private bool CanKeepDraft(ConversationViewModel conversation) => conversation == _nearbyConversation || CanPinChat(conversation);

        private Guid DraftTarget(ConversationViewModel conversation) => conversation == _nearbyConversation ? Guid.Empty : conversation.TargetId;
    }
}
