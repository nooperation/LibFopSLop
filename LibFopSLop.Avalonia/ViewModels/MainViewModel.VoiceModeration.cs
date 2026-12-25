using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client.Voice;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// A group moderator's say over who is heard in the group's call (LLIMSpeakerMgr::moderateVoiceParticipant and
    /// moderateVoiceAllParticipants, llspeakers.cpp:841-960), and telling the user when a moderator turned their voice off.
    /// </summary>
    public sealed partial class MainViewModel
    {
        private bool _voiceStoppedByModerator;
        private Guid _voiceStoppedIn;
        private long _voiceCallChangedAt;

        /// <summary>Whether the user moderates this chat and is in its call.</summary>
        public bool CanModerateVoice(ConversationViewModel conversation) =>
            _voice is { CallState: VoiceCallState.Connected }
            && CanModerateChat(conversation, Guid.Empty)
            && _voiceCallSession == (_session.Client?.Groups.GetChatSessionId(conversation.TargetId) ?? conversation.TargetId);

        /// <summary>Whether a moderator turned someone's voice off, or null when they are not in the call.</summary>
        public bool? IsVoiceStopped(Guid agentId)
        {
            foreach (var participant in _voice?.Participants ?? [])
            {
                if (participant.AgentId == agentId)
                {
                    return participant.IsModeratorMuted;
                }
            }

            return null;
        }

        public async Task SetVoiceStoppedAsync(ConversationViewModel conversation, Guid agentId, string name, bool stop)
        {
            if (_session.Client is not { } client || CanModerateVoice(conversation) == false)
            {
                return;
            }

            try
            {
                await client.Chat.MuteConferenceSpeakerAsync(_voiceCallSession, agentId, muteVoice: stop, cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                StatusDetail = $"{name} can {(stop ? "no longer" : "again")} be heard in {conversation.Title}.";
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                StatusDetail = $"The voice of {name} was not changed: {ErrorText.Describe(exception)}";
            }

            DiagnosticsHub.Record("chat-moderation", StatusDetail, new { group = conversation.TargetId, agentId, voiceStopped = stop });
        }

        /// <summary>
        /// Turns everyone's voice off or on, for those who join later too. Those the grid leaves in the other state, because the
        /// call was in the wanted one already, are changed one by one (forceVoiceModeratedMode).
        /// </summary>
        public async Task SetEveryonesVoiceStoppedAsync(ConversationViewModel conversation, bool stop)
        {
            if (_session.Client is not { } client || CanModerateVoice(conversation) == false)
            {
                return;
            }

            if (stop && ConfirmAsync is { } confirm
                && await confirm($"Turn off everyone's voice in {conversation.Title}?", "Yours goes off too, and so does that of people who join later. You can allow single people, or everyone again.").ConfigureAwait(true) == false)
            {
                return;
            }

            var session = _voiceCallSession;
            try
            {
                await client.Chat.UpdateConferenceModerationAsync(session, stop, _sessionLifetime.Token).ConfigureAwait(true);
                await Task.Delay(TimeSpan.FromSeconds(2), _sessionLifetime.Token).ConfigureAwait(true);
                foreach (var participant in CanModerateVoice(conversation) ? _voice?.Participants ?? [] : [])
                {
                    if (participant.IsSelf == false && participant.IsModeratorMuted != stop)
                    {
                        await client.Chat.MuteConferenceSpeakerAsync(session, participant.AgentId, muteVoice: stop, cancellationToken: _sessionLifetime.Token).ConfigureAwait(true);
                    }
                }

                StatusDetail = $"Everyone's voice is {(stop ? "off" : "on")} in {conversation.Title}.";
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                StatusDetail = $"The voices were not changed: {ErrorText.Describe(exception)}";
            }

            DiagnosticsHub.Record("chat-moderation", StatusDetail, new { group = conversation.TargetId, everyone = true, voiceStopped = stop });
        }

        /// <summary>LLNearbyVoiceModeration::setMutedInfo: says so once, and lets go of the speak control.</summary>
        private void NoteOwnVoiceModeration(bool stopped)
        {
            if (_voiceStoppedIn != _voiceCallSession)
            {
                // Another call, or back to nearby voice: what a moderator did in the last one is over
                _voiceStoppedIn = _voiceCallSession;
                _voiceStoppedByModerator = false;
                _voiceCallChangedAt = Environment.TickCount64;
            }

            if (Environment.TickCount64 - _voiceCallChangedAt < 5000)
            {
                // The last call's list of people is still there for a moment
                return;
            }

            if (stopped && VoicePttState)
            {
                SetVoicePttState(false);
            }

            if (stopped == _voiceStoppedByModerator)
            {
                return;
            }

            _voiceStoppedByModerator = stopped;
            var text = stopped ? "A moderator turned your voice off. Nobody can hear you." : "A moderator turned your voice on again.";
            AddSystemMessage(text, ChatMessageKind.System);
            Announcer.Announce(text, AnnouncementPriority.Assertive);
            DiagnosticsHub.Record("voice", text, new { stopped, call = _voiceCallSession });
        }
    }
}
