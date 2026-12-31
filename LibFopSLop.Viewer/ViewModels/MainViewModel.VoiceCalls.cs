using LibFopSLop.Avalonia.Models;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Client;
using LibFopSLop.Client.Voice;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// Voice calls (V12): p2p calls placed from the Nearby menu or answered from the incoming-call bar, and group/ad-hoc
    /// call invitations. WebRTC p2p calls use the multiagent mechanism (llimview.cpp:825-842): "start p2p voice" on the
    /// p2p IM session id, then ChatSessionRequest "call" for the channel, joined as an ad-hoc session that rings until the
    /// other resident joins and hangs up when they leave. Only one voice session runs at a time, so spatial voice pauses
    /// during a call. Incoming calls follow LLIncomingCallDialog::processCallResponse (llimview.cpp:3091-3240).
    /// </summary>
    public sealed partial class MainViewModel
    {
        /// <summary>How long a resident's call waits for an answer (floater_incoming_call.xml, "lifetime").</summary>
        internal static readonly TimeSpan CallRings = TimeSpan.FromSeconds(30);

        private VoiceCallInvitationEvent? _incomingCall;
        private long _incomingCallSince;
        private string _voiceCallPeer = string.Empty;
        // Empty in the call of a group or conference
        private Guid _voiceCallPeerId;
        private Guid _voiceCallSession;
        private VoiceCallState _voiceCallSeenState;
        private string _voiceCallText = string.Empty;

        /// <summary>Whom the current call is with (resident or session name), empty when not in a call.</summary>
        public string VoiceCallPeer => _voiceCallPeerId == Guid.Empty ? _voiceCallPeer : DisplayNameFor(_voiceCallPeerId, _voiceCallPeer);

        /// <summary>True while a call is connecting, ringing or connected (shows Hang up).</summary>
        public bool InVoiceCall => _voice?.CallState is VoiceCallState.Connecting or VoiceCallState.Ringing or VoiceCallState.Connected;

        /// <summary>Voice is on and no call is running (the conversation Call buttons).</summary>
        public bool CanStartVoiceCall => _voice is not null && !InVoiceCall;

        /// <summary>The call line in the status bar ("Calling …", "In a call with …"), empty when not in a call.</summary>
        public string VoiceCallText
        {
            get => _voiceCallText;
            private set => SetProperty(ref _voiceCallText, value);
        }

        public bool HasIncomingVoiceCall => _incomingCall is not null;

        /// <summary>The call that waits for an answer.</summary>
        public VoiceCallInvitationEvent? IncomingVoiceCall => _incomingCall;

        /// <summary>A resident called and got no answer in time.</summary>
        public event EventHandler<VoiceCallInvitationEvent>? VoiceCallMissed;

        /// <summary>A call ended without the user hanging up; what to say about it.</summary>
        public event EventHandler<string>? VoiceCallEnded;

        /// <summary>The incoming-call bar text (LLIncomingCallDialog's VoiceInviteP2P / VoiceInviteGroup lines).</summary>
        public string IncomingVoiceCallText => _incomingCall switch
        {
            null => string.Empty,
            { P2P: true } call => $"{DisplayNameFor(call.CallerId, call.CallerName)} is calling you.",
            { } call => $"{DisplayNameFor(call.CallerId, call.CallerName)} has joined a voice call in {(call.SessionName.Length > 0 ? call.SessionName : "a conference")}.",
        };

        /// <summary>Places a p2p call (the avatar menu's Call). Leaves spatial voice until the call ends.</summary>
        public async Task<string> StartVoiceCallAsync(Guid agentId, string name)
        {
            if (_session.Client is not { } client || _voice is not { } voice)
            {
                return "Voice is off.";
            }

            try
            {
                var sessionId = await client.Chat.StartP2PVoiceAsync(agentId).ConfigureAwait(true);
                var channel = await client.Chat.RequestVoiceCallAsync(sessionId).ConfigureAwait(true);
                BeginCall(voice, sessionId, name, channel, outgoingP2P: true, peerId: agentId);
                DiagnosticsHub.Record("voice", "Voice call started.", new { agentId, sessionId, channel.ChannelUri });
                return "Calling.";
            }
            catch (Exception error) when (error is ConferenceException or LibFopSLop.Protocol.Http.GridException or InvalidOperationException)
            {
                var code = error is ConferenceException conference ? conference.Code : error.Message;
                DiagnosticsHub.Record("voice", "Voice call failed to start.", new { agentId, error = code });
                AddSystemMessage($"Could not call {name}: {code}.", ChatMessageKind.System);
                return code;
            }
        }

        /// <summary>
        /// Joins a group's voice call (LLGroupActions::startCall): the group chat session starts, then ChatSessionRequest
        /// "call" on its session returns the channel; members get a voice invitation (invitation_type 0).
        /// </summary>
        public async Task<string> StartGroupVoiceCallAsync(Guid groupId, string groupName)
        {
            if (_session.Client is not { } client || _voice is not { } voice)
            {
                return "Voice is off.";
            }

            try
            {
                await OpenGroupChatByIdAsync(groupId, groupName).ConfigureAwait(true);
            }
            catch (Exception error) when (error is ConferenceException or LibFopSLop.Protocol.Http.GridException or InvalidOperationException)
            {
                AddSystemMessage($"Could not join voice in {groupName}: {error.Message}.", ChatMessageKind.System);
                return error.Message;
            }

            return await StartSessionVoiceCallAsync(client, voice, client.Groups.GetChatSessionId(groupId) ?? groupId, groupName).ConfigureAwait(true);
        }

        /// <summary>Joins an ad-hoc conference's voice call (ChatSessionRequest "call" on the conference session).</summary>
        public Task<string> StartConferenceVoiceCallAsync(Guid sessionId, string title)
        {
            return _session.Client is { } client && _voice is { } voice
                ? StartSessionVoiceCallAsync(client, voice, sessionId, title)
                : Task.FromResult("Voice is off.");
        }

        /// <summary>The Call button of a conversation: p2p for an IM, the session's voice channel otherwise.</summary>
        public Task<string> StartConversationVoiceCallAsync(ConversationViewModel conversation) => conversation.Kind switch
        {
            ConversationKind.Direct => StartVoiceCallAsync(conversation.TargetId, conversation.Title),
            ConversationKind.Group => StartGroupVoiceCallAsync(conversation.TargetId, conversation.Title),
            ConversationKind.Conference => StartConferenceVoiceCallAsync(conversation.TargetId, conversation.Title),
            _ => Task.FromResult("Nearby chat has no call."),
        };

        private async Task<string> StartSessionVoiceCallAsync(SecondLifeClient client, VoiceSession voice, Guid sessionId, string name)
        {
            try
            {
                var channel = await client.Chat.RequestVoiceCallAsync(sessionId).ConfigureAwait(true);
                BeginCall(voice, sessionId, name, channel, outgoingP2P: false, peerId: Guid.Empty);
                DiagnosticsHub.Record("voice", "Session voice call started.", new { sessionId, name, channel.ChannelUri });
                return "Joined.";
            }
            catch (Exception error) when (error is ConferenceException or LibFopSLop.Protocol.Http.GridException or InvalidOperationException)
            {
                var code = error is ConferenceException conference ? conference.Code : error.Message;
                DiagnosticsHub.Record("voice", "Session voice call failed.", new { sessionId, error = code });
                AddSystemMessage($"Could not join voice in {name}: {code}.", ChatMessageKind.System);
                return code;
            }
        }

        /// <summary>Answers the pending invitation (Accept on the incoming-call bar).</summary>
        public async Task<string> AcceptVoiceCallAsync()
        {
            if (_incomingCall is not { } call || _session.Client is not { } client || _voice is not { } voice)
            {
                return "No call to answer.";
            }

            SetIncomingCall(null);
            try
            {
                if (!call.P2P)
                {
                    await client.Chat.AcceptVoiceInvitationAsync(call.SessionId).ConfigureAwait(true);
                }

                var channel = call.Channel ?? await client.Chat.RequestVoiceCallAsync(call.SessionId).ConfigureAwait(true);
                BeginCall(voice, call.SessionId, call.P2P ? call.CallerName : (call.SessionName.Length > 0 ? call.SessionName : call.CallerName),
                    channel, outgoingP2P: false, peerId: call.P2P ? call.CallerId : Guid.Empty);
                DiagnosticsHub.Record("voice", "Voice call answered.", new { call.SessionId, call.CallerId, call.P2P, channelInInvite = call.Channel is not null });
                return "Answered.";
            }
            catch (Exception error) when (error is ConferenceException or LibFopSLop.Protocol.Http.GridException or InvalidOperationException)
            {
                var code = error is ConferenceException conference ? conference.Code : error.Message;
                DiagnosticsHub.Record("voice", "Voice call answer failed.", new { call.SessionId, error = code });
                AddSystemMessage($"Could not join the call: {code}.", ChatMessageKind.System);
                return code;
            }
        }

        /// <summary>Declines the pending invitation ("decline p2p voice" / "decline invitation").</summary>
        public async Task DeclineVoiceCallAsync()
        {
            if (_incomingCall is not { } call || _session.Client is not { } client)
            {
                return;
            }

            SetIncomingCall(null);
            try
            {
                await client.Chat.DeclineConferenceAsync(call.SessionId, call.P2P).ConfigureAwait(true);
            }
            catch (Exception error) when (error is LibFopSLop.Protocol.Http.GridException or InvalidOperationException)
            {
            }

            DiagnosticsHub.Record("voice", "Voice call declined.", new { call.SessionId, call.CallerId, call.P2P });
        }

        /// <summary>Hang up (LLVoiceChannel::deactivate): back to spatial voice.</summary>
        public void HangUpVoiceCall()
        {
            if (_voice is { } voice && voice.Call is not null)
            {
                voice.LeaveCall();
                DiagnosticsHub.Record("voice", "Voice call hung up.", new { sessionId = _voiceCallSession });
                SetVoicePttState(false);
                Announcer.Announce("Call ended.", AnnouncementPriority.Polite);
            }

            _voiceCallPeer = string.Empty;
            _voiceCallPeerId = Guid.Empty;
            _voiceCallSession = Guid.Empty;
            NotifyVoiceCall();
        }

        private void HandleVoiceCallInvitation(VoiceCallInvitationEvent invitation)
        {
            if (invitation.AutoDeclined)
            {
                DiagnosticsHub.Record("voice", "Voice call from a muted resident declined.", new { invitation.SessionId, invitation.CallerId, invitation.CallerName });
                return;
            }

            // Voice invites are not shown unless voice is on (llimview.cpp:4443-4447).
            if (_voice is null)
            {
                DiagnosticsHub.Record("voice", "Voice call invitation ignored (voice off).", new { invitation.SessionId, invitation.CallerId });
                return;
            }

            if (HoldsBack(invitation) || DeclinesWhileUndisturbed(invitation))
            {
                return;
            }

            SetIncomingCall(invitation);
            PlayMessageSound(MessageSounds.VoiceCall);
            DiagnosticsHub.Record("voice", "Voice call invitation.", new
            {
                invitation.SessionId,
                invitation.CallerId,
                invitation.CallerName,
                invitation.P2P,
                channelInInvite = invitation.Channel is not null,
            });
            Announcer.Announce(IncomingVoiceCallText, AnnouncementPriority.Assertive);
        }

        /// <summary>
        /// Do Not Disturb declines every call, says so in the chat with the caller, and sends them the usual answer
        /// (LLIMMgr::inviteToSession, llimview.cpp:3734-3765).
        /// </summary>
        private bool DeclinesWhileUndisturbed(VoiceCallInvitationEvent invitation)
        {
            if (IsDoNotDisturbOn() == false)
            {
                return false;
            }

            const string Declined = "You automatically rejected the voice call while 'Do Not Disturb' was on.";
            var conversation = _groupMap.ContainsKey(invitation.SessionId)
                ? FindConversationForSession(invitation.SessionId)
                : GetOrCreateDirectConversation(invitation.CallerId, invitation.CallerName, select: false);
            AddMessageTo(conversation ?? _nearbyConversation, "System", Guid.Empty, Declined, ChatMessageKind.System, markUnread: conversation is not null, isOwn: false);
            DiagnosticsHub.Record("voice", "Voice call declined (Do Not Disturb).", new { invitation.SessionId, invitation.CallerId, invitation.P2P });
            _ = DeclineSessionAsync(invitation.SessionId, invitation.P2P);
            _ = SendDoNotDisturbAnswerAsync(invitation.CallerId);
            return true;
        }

        private async Task SendDoNotDisturbAnswerAsync(Guid callerId)
        {
            try
            {
                if (_session.Client is { } client)
                {
                    await client.Chat.SendAutoResponseAsync(callerId, DoNotDisturbResponse, _sessionLifetime.Token).ConfigureAwait(true);
                }
            }
            catch (Exception exception) when (exception is OperationCanceledException or RlvRestrictedException or InvalidOperationException)
            {
                // The session ended, or @sendim keeps every message in
            }
        }

        private void BeginCall(VoiceSession voice, Guid sessionId, string peer, VoiceCallChannel channel, bool outgoingP2P, Guid peerId)
        {
            var p2p = peerId != Guid.Empty;
            _voiceCallSession = sessionId;
            _voiceCallPeer = peer;
            _voiceCallPeerId = peerId;
            voice.JoinCall(channel, waitForPeer: outgoingP2P, hangUpWhenAlone: p2p);
            // The mic starts on for p2p calls when the speak control toggles (LLVoiceChannelP2P::activate), and off for a
            // group's (LLVoiceChannelGroup::handleStatusChange): nobody means to talk to a whole group with what was open nearby
            if (p2p == false)
            {
                SetVoicePttState(false);
            }
            else if (_settings.PushToTalkToggle)
            {
                SetVoicePttState(true);
            }

            NotifyVoiceCall();
        }

        private void SetIncomingCall(VoiceCallInvitationEvent? call)
        {
            _incomingCall = call;
            _incomingCallSince = Environment.TickCount64;
            OnPropertyChanged(nameof(HasIncomingVoiceCall));
            OnPropertyChanged(nameof(IncomingVoiceCallText));
        }

        /// <summary>Per voice tick: follows the call state, announces the end and returns to spatial voice.</summary>
        private void UpdateVoiceCall(VoiceSession voice)
        {
            if (_incomingCall is { P2P: true } waiting && Environment.TickCount64 - _incomingCallSince > CallRings.TotalMilliseconds)
            {
                MissCall(waiting);
            }

            var state = voice.CallState;
            if (state != _voiceCallSeenState)
            {
                _voiceCallSeenState = state;
                DiagnosticsHub.Record("voice", "Voice call state.", new { state = state.ToString(), peer = _voiceCallPeer, reason = voice.CallEndReason });
                if (state == VoiceCallState.Connected)
                {
                    Announcer.Announce($"Connected to {VoiceCallPeer}.", AnnouncementPriority.Polite);
                }
                else if (state == VoiceCallState.Ended)
                {
                    var ending = voice.CallEndReason switch
                    {
                        "PeerLeft" => $"{VoiceCallPeer} left the call.",
                        "NoAnswer" => $"{VoiceCallPeer} did not answer.",
                        var reason => $"The call ended ({reason}).",
                    };
                    AddSystemMessage(ending, ChatMessageKind.System);
                    Announcer.Announce(ending, AnnouncementPriority.Polite);
                    VoiceCallEnded?.Invoke(this, ending);
                    voice.LeaveCall();
                    // Else everyone nearby would hear what is said next (LLVoiceChannel::deactivate, llvoicechannel.cpp:221-227)
                    SetVoicePttState(false);
                    _voiceCallPeer = string.Empty;
                    _voiceCallPeerId = Guid.Empty;
                    _voiceCallSession = Guid.Empty;
                }

                NotifyVoiceCall();
            }

            VoiceCallText = voice.CallState switch
            {
                VoiceCallState.Connecting => $"Connecting to {VoiceCallPeer}…",
                VoiceCallState.Ringing => $"Calling {VoiceCallPeer}…",
                VoiceCallState.Connected => $"In a call with {VoiceCallPeer}",
                _ => string.Empty,
            };
        }

        /// <summary>LLIncomingCallDialog::onLifetimeExpired: declined, and noted in the chat with the caller.</summary>
        private void MissCall(VoiceCallInvitationEvent call)
        {
            _ = DeclineVoiceCallAsync();
            var conversation = GetOrCreateDirectConversation(call.CallerId, call.CallerName, select: false);
            AddMessageTo(conversation, "System", Guid.Empty, "You missed a voice call.", ChatMessageKind.System, markUnread: true, isOwn: false);
            DiagnosticsHub.Record("voice", "Voice call missed.", new { call.SessionId, call.CallerId });
            VoiceCallMissed?.Invoke(this, call);
        }

        private void NotifyVoiceCall()
        {
            OnPropertyChanged(nameof(InVoiceCall));
            OnPropertyChanged(nameof(CanStartVoiceCall));
            OnPropertyChanged(nameof(VoiceCallPeer));
        }

        /// <summary>The call block of <c>/status.voice</c>.</summary>
        internal object VoiceCallDiagnostics() => new
        {
            state = _voice?.CallState.ToString() ?? "None",
            peer = _voiceCallPeer,
            sessionId = _voiceCallSession,
            channel = _voice?.Call?.ChannelUri,
            endReason = _voice?.CallEndReason,
            text = VoiceCallText,
            incoming = _incomingCall is { } call ? new { call.SessionId, call.CallerId, call.CallerName, call.P2P, channelInInvite = call.Channel is not null } : null,
        };
    }
}
