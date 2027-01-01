using System.Collections.Concurrent;
using System.Text;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    public sealed class ChatClient
    {
        private const int MaxChatBytes = 1023;

        private readonly SecondLifeClient _client;
        private readonly ConcurrentDictionary<Guid, byte> _muted = new();

        internal ChatClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>PlayChatAnim (default on): the avatar talks, whispers or shouts with its hands when nearby chat is sent.</summary>
        public bool AnimatesSpeech { get; set; } = true;

        private ClientSession GetConnectedSession()
        {
            return _client.GetConnectedSession();
        }

        /// <summary>
        /// Reads the pending offline messages through the ReadOfflineMsgs capability. Reading them marks them delivered,
        /// so call once after login and use the returned list instead of polling.
        /// </summary>
        public async Task<IReadOnlyList<OfflineMessage>> FetchOfflineMessagesAsync(CancellationToken cancellationToken = default)
        {
            return await GetConnectedSession().FetchOfflineMessagesAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Viewer-equivalent offline-message request: capability when all three offline-related caps are granted, else
        /// the legacy UDP request, with a capability-failure fallback. Only the first call per session does work.
        /// </summary>
        public Task<OfflineMessageRetrieval> RetrieveOfflineMessagesAsync(bool allowLegacyFallback = true, CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().RetrieveOfflineMessagesAsync(allowLegacyFallback, cancellationToken);
        }

        /// <summary>Sends the legacy RetrieveInstantMessages request; any pending messages then arrive as normal IM events.</summary>
        public Task RequestLegacyOfflineMessagesAsync(CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().RequestLegacyOfflineMessagesAsync(cancellationToken);
        }
        /// <summary>Locally suppresses text from a resident or object, including nearby chat from objects owned by that resident. Does not change the grid mute list.</summary>
        public void Mute(Guid id)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
            _client.ThrowIfDisposed();
            _muted.TryAdd(id, 0);
        }

        /// <summary>
        /// Persists a mute entry on the grid and applies it to local filtering. A by-name mute uses an empty id, as the
        /// viewer's legacy mutes do; other types require a non-empty id.
        /// </summary>
        public async Task<ObjectMuteEntry> AddServerMuteAsync(Guid id, string name, ObjectMuteType type = ObjectMuteType.Agent, uint flags = 0, CancellationToken cancellationToken = default)
        {
            if (type != ObjectMuteType.ByName)
            {
                ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
            }

            ArgumentNullException.ThrowIfNull(name);
            // Not added to the local text filter: that one silences every channel, while the entry says which are blocked.
            return await GetConnectedSession().ApplyMuteAsync(new ObjectMuteEntry(id, name, type, flags), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// LLAvatarActions::toggleMuteVoice (llavataractions.cpp:1188-1211, llmutelist.cpp LLMuteList::add/remove with
        /// flagVoiceChat): mutes only this resident's voice, keeping any other muted channels, or gives voice back and
        /// drops the entry once nothing is muted. Returns whether the voice is muted afterwards.
        /// </summary>
        public async Task<bool> ToggleVoiceMuteAsync(Guid id, string name, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
            var session = GetConnectedSession();
            var existing = session.AppliedMutes.FirstOrDefault(mute => mute.Id == id && mute.Type != ObjectMuteType.ByName)
                ?? session.ServerMutes.FirstOrDefault(mute => mute.Id == id && mute.Type != ObjectMuteType.ByName);
            if (session.IsVoiceMuted(id))
            {
                if (existing is not null)
                {
                    await session.RemoveMuteFlagsAsync(existing, ObjectMuteFlags.DontMuteVoiceChat, cancellationToken).ConfigureAwait(false);
                }

                return session.IsVoiceMuted(id);
            }

            // AddServerMuteAsync takes the channels to mute (LLMuteList::add's flags); the session keeps the other bits.
            await AddServerMuteAsync(id, existing?.Name ?? name, ObjectMuteType.Agent, ObjectMuteFlags.DontMuteVoiceChat, cancellationToken).ConfigureAwait(false);
            return session.IsVoiceMuted(id);
        }

        /// <summary><c>LLMuteList::isMuted(id, LLMute::flagVoiceChat)</c>: this resident's voice is muted (false when offline).</summary>
        public bool IsVoiceMuted(Guid id)
        {
            _client.ThrowIfDisposed();
            return _client.GetConnectedSessionOrNull()?.IsVoiceMuted(id) == true;
        }

        /// <summary>
        /// Partial unmute: grants the supplied behavior flags back, resends the entry while any channel stays muted,
        /// and removes it once every channel is allowed (LLMuteList::remove).
        /// </summary>
        public Task RemoveServerMuteFlagsAsync(ObjectMuteEntry entry, uint flags, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(entry);
            return GetConnectedSession().RemoveMuteFlagsAsync(entry, flags, cancellationToken);
        }

        /// <summary>Removes only a server mute this client applied, and stops filtering it locally.</summary>
        public async Task RemoveServerMuteAsync(Guid id, string name, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
            ArgumentNullException.ThrowIfNull(name);
            await GetConnectedSession().RemoveMuteAsync(id, name, cancellationToken).ConfigureAwait(false);
            _muted.TryRemove(id, out _);
        }

        /// <summary>Removes a legacy by-name mute downloaded from the server by sending a null object id.</summary>
        public Task RemoveServerMuteByNameAsync(string name, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            return GetConnectedSession().RemoveMuteByNameAsync(name, cancellationToken);
        }

        /// <summary>Server mute entries this client applied during this session, not the grid's whole list.</summary>
        public IReadOnlyList<ObjectMuteEntry> AppliedServerMutes => GetConnectedSession().AppliedMutes;

        /// <summary>The last stored mute list downloaded from the simulator, if any.</summary>
        public IReadOnlyList<ObjectMuteEntry> ServerMutes => GetConnectedSession().ServerMutes;

        /// <summary>True once the startup mute request was answered by a file, the local cache, or emptymutelist.</summary>
        public bool HasLoadedServerMuteList => GetConnectedSession().ServerMuteListSatisfied;

        /// <summary>Downloads the stored mute list file the simulator advertised and parses it.</summary>
        /// <summary>
        /// Requests the stored mute list from the simulator. A zero CRC forces the file; the resulting
        /// MuteListUpdate (or a cache-preferred answer) then feeds <see cref="DownloadServerMutesAsync"/>.
        /// </summary>
        public Task RequestServerMuteListAsync(uint muteCrc = 0, CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().RequestServerMuteListAsync(muteCrc, cancellationToken);
        }

        /// <summary>
        /// Requests the stored mute list with the CRC of this account's cache file, as the viewer does at startup.
        /// A missing cache produces CRC 0, which forces the simulator to send its file.
        /// </summary>
        public Task RequestServerMuteListAsync(CancellationToken cancellationToken)
        {
            return GetConnectedSession().RequestServerMuteListAsync(cancellationToken);
        }
        public Task<IReadOnlyList<ObjectMuteEntry>> DownloadServerMutesAsync(string fileName, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
            return GetConnectedSession().DownloadMuteListAsync(fileName, cancellationToken);
        }
        public void Unmute(Guid id)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(id, Guid.Empty);
            _client.ThrowIfDisposed();
            _muted.TryRemove(id, out _);
        }

        /// <summary>
        /// <c>LLMuteList::isMuted(id, LLMute::flagObjectSounds)</c>: true when sounds from this avatar or object (its
        /// linkset root) are muted, honouring a mute's object-sound exemption.
        /// </summary>
        public bool IsSoundMuted(Guid id)
        {
            _client.ThrowIfDisposed();
            return GetConnectedSession().IsSoundMuted(id);
        }

        /// <summary>
        /// True when text from this resident or object is hidden: by <see cref="Mute"/>, or by a block list entry that
        /// covers text chat (<c>LLMuteList::isMuted(id, LLMute::flagTextChat)</c>).
        /// </summary>
        public bool IsMuted(Guid id)
        {
            _client.ThrowIfDisposed();
            return ContainsMuted(id) || _client.GetConnectedSessionOrNull()?.IsTextMuted(id) == true;
        }

        internal bool ContainsMuted(Guid id)
        {
            return _muted.ContainsKey(id);
        }

        /// <summary>Lists the account's persistent-chat conversations (direct, group and ad-hoc) from the chat service.</summary>
        public Task<IReadOnlyList<Protocol.Http.PersistentChatConversation>> GetPersistentConversationsAsync(CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().GetPersistentChatConversationsAsync(cancellationToken);
        }

        /// <summary>
        /// Reads one page of service-side direct-message history. Pages arrive newest first; pass the previous page's
        /// <c>NextCursor</c> as <paramref name="beforeMessageId"/> to walk backwards.
        /// </summary>
        public Task<Protocol.Http.PersistentChatPage> GetPersistentHistoryAsync(Guid residentId, string? beforeMessageId = null, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(residentId, Guid.Empty);
            return GetConnectedSession().GetPersistentChatHistoryAsync(residentId, beforeMessageId, cancellationToken);
        }
        public Task SetTypingAsync(Guid recipient, bool typing, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(recipient, Guid.Empty);
            return GetConnectedSession().SetInstantMessageTypingAsync(recipient, typing, cancellationToken);
        }

        /// <summary>Requests stored messages through the viewer's legacy UDP path. Results arrive as events; there is no end-of-batch packet.</summary>
        public Task RequestOfflineMessagesAsync(CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().RequestOfflineMessagesAsync(cancellationToken);
        }

        /// <summary>Queues departure and stops sending to the conference locally.</summary>
        public Task LeaveConferenceAsync(Guid conferenceId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(conferenceId, Guid.Empty);
            return GetConnectedSession().LeaveConferenceAsync(conferenceId, cancellationToken);
        }

        internal static void ValidateResidentMessage(Guid resident, string text, int maxBytes)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(resident, Guid.Empty);
            ArgumentNullException.ThrowIfNull(text);
            if (text.Contains('\0') || System.Text.Encoding.UTF8.GetByteCount(text) > maxBytes)
            {
                throw new ArgumentException("The message contains NUL or exceeds the UTF-8 limit.", nameof(text));
            }
        }

        public Task SendDirectAsync(Guid recipient, string text, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(recipient, Guid.Empty);
            _client.Rlv.DemandSendInstantMessage(recipient, text);
            return QueueChat(text, NearbyChatKind.Normal, recipient, false, cancellationToken);
        }

        /// <summary>
        /// Sends a direct IM with the viewer's offline flag; use it for a buddy known to be offline so the service stores
        /// the message instead of treating it as a live session message.
        /// </summary>
        public Task SendDirectAsync(Guid recipient, string text, bool offline, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(recipient, Guid.Empty);
            _client.Rlv.DemandSendInstantMessage(recipient, text);
            return QueueChat(text, NearbyChatKind.Normal, recipient, false, offline, cancellationToken);
        }

        /// <summary>
        /// Sends an automatic answer the way a Do Not Disturb response goes out (IM_DO_NOT_DISTURB_AUTO_RESPONSE), so the
        /// other viewer shows it without answering it in turn.
        /// </summary>
        public Task SendAutoResponseAsync(Guid recipient, string text, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(recipient, Guid.Empty);
            ArgumentException.ThrowIfNullOrWhiteSpace(text);
            _client.Rlv.DemandSendInstantMessage(recipient, text);
            return _client.GetActiveSession().SendAutoResponseAsync(recipient, text, cancellationToken);
        }

        /// <summary>Starts an ad-hoc text conference and waits for its simulator-assigned ID.</summary>
        public Task<Guid> StartConferenceAsync(IEnumerable<Guid> invitees, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(invitees);
            var session = GetConnectedSession();
            var agents = invitees.Distinct().ToArray();
            if (agents.Length == 0 || agents.Contains(Guid.Empty) || agents.Contains(session.AgentId))
            {
                throw new ArgumentException("Supply at least one other avatar ID.", nameof(invitees));
            }

            _client.Rlv.DemandStartConference(agents);
            return session.StartConferenceAsync(agents, cancellationToken);
        }

        public Task AcceptConferenceAsync(Guid conferenceId, CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().AcceptConferenceAsync(conferenceId, cancellationToken);
        }

        /// <summary>Starts a WebRTC-style p2p voice session and returns its session id; 400 reports SessionDoesNotExist.</summary>
        public Task<Guid> StartP2PVoiceAsync(Guid otherParticipant, string voiceServerType = "webrtc", CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(otherParticipant, Guid.Empty);
            return GetConnectedSession().StartP2PVoiceAsync(otherParticipant, voiceServerType, cancellationToken);
        }

        /// <summary>ChatSessionRequest "call": the voice channel of a group, ad-hoc or p2p session (403 reports VoiceNotAllowed).</summary>
        public Task<VoiceCallChannel> RequestVoiceCallAsync(Guid sessionId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(sessionId, Guid.Empty);
            return GetConnectedSession().RequestVoiceCallAsync(sessionId, cancellationToken);
        }

        /// <summary>"accept invitation" for a group or ad-hoc voice call (p2p calls need no post).</summary>
        public Task AcceptVoiceInvitationAsync(Guid sessionId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(sessionId, Guid.Empty);
            return GetConnectedSession().AcceptVoiceInvitationAsync(sessionId, cancellationToken);
        }

        /// <summary>Invites more residents into an existing conference session.</summary>
        public Task InviteToConferenceAsync(Guid conferenceId, IReadOnlyList<Guid> invitees, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(conferenceId, Guid.Empty);
            ArgumentNullException.ThrowIfNull(invitees);
            var session = GetConnectedSession();
            _client.Rlv.DemandStartConference(invitees);
            return session.InviteToConferenceAsync(conferenceId, invitees, cancellationToken);
        }

        /// <summary>Moderator mute for one speaker's text and/or voice channel.</summary>
        public Task MuteConferenceSpeakerAsync(Guid conferenceId, Guid speakerId, bool? muteText = null, bool? muteVoice = null, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(conferenceId, Guid.Empty);
            return GetConnectedSession().MuteConferenceSpeakerAsync(conferenceId, speakerId, muteText, muteVoice, cancellationToken);
        }

        /// <summary>Sets the session-wide moderated voice mode.</summary>
        public Task UpdateConferenceModerationAsync(Guid conferenceId, bool disallowVoice, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(conferenceId, Guid.Empty);
            return GetConnectedSession().UpdateConferenceModerationAsync(conferenceId, disallowVoice, cancellationToken);
        }

        /// <summary>Declines a text conference invitation or a p2p voice invitation through ChatSessionRequest.</summary>
        public Task DeclineConferenceAsync(Guid conferenceId, bool p2pVoice = false, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(conferenceId, Guid.Empty);
            return GetConnectedSession().DeclineConferenceAsync(conferenceId, p2pVoice, cancellationToken);
        }

        /// <summary>Fetches chat-server history for a session, oldest to newest.</summary>
        public Task<IReadOnlyList<ConferenceHistoryEntry>> FetchConferenceHistoryAsync(Guid conferenceId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(conferenceId, Guid.Empty);
            return GetConnectedSession().FetchConferenceHistoryAsync(conferenceId, cancellationToken);
        }

        /// <summary>
        /// The agents currently in a known group or conference session, ordered by id. The list is seeded from the
        /// start/accept reply's agent_info and kept current by ChatterBoxSessionAgentListUpdates bodies.
        /// </summary>
        public IReadOnlyList<ChatSessionParticipant> GetSessionParticipants(Guid sessionId)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(sessionId, Guid.Empty);
            return GetConnectedSession().GetChatSessionParticipants(sessionId);
        }

        public Task SendConferenceMessageAsync(Guid conferenceId, string text, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(conferenceId, Guid.Empty);
            _client.Rlv.DemandSendConference(conferenceId, text);
            return QueueChat(text, NearbyChatKind.Normal, conferenceId, true, cancellationToken);
        }

        /// <summary>Queues reliable channel-zero speech locally; it does not confirm reception or display.</summary>
        // The channel that "//" speaks on again, whether a typed line or a gesture named it (sLastSpecialChatChannel)
        private int _lastSpecialChannel;

        /// <summary>Takes the channel off the start of a line, see <see cref="ChatChannelParser"/>.</summary>
        public string StripChannel(string text, out int channel) => ChatChannelParser.Strip(text, ref _lastSpecialChannel, out channel);

        public Task SendNearbyAsync(string text, CancellationToken cancellationToken = default)
        {
            return SendNearbyAsync(text, NearbyChatKind.Normal, cancellationToken);
        }

        public Task SendNearbyAsync(string text, NearbyChatKind kind, CancellationToken cancellationToken = default)
        {
            return SendNearbyAsync(text, kind, channel: 0, cancellationToken);
        }

        /// <summary>
        /// Queues reliable nearby chat. Non-negative channels use ChatFromViewer's channel field; negative channels use
        /// ScriptDialogReply addressed to the agent, matching send_chat_from_viewer (llfloaterimnearbychat.cpp:958-990).
        /// </summary>
        public Task SendNearbyAsync(string text, NearbyChatKind kind, int channel, CancellationToken cancellationToken = default)
        {
            if (kind is not (NearbyChatKind.Normal or NearbyChatKind.Whisper or NearbyChatKind.Shout))
            {
                throw new ArgumentOutOfRangeException(nameof(kind));
            }

            if (_client.Rlv.FilterNearbyChat(text, kind, channel) is { } filtered)
            {
                return SendFilteredNearbyAsync(filtered, channel, cancellationToken);
            }

            return QueueChat(text, kind, Guid.Empty, false, channel, cancellationToken);
        }

        /// <summary>Sends nearby chat as the RLV restrictions left it: rewritten, quieter, redirected to channels, or not at all.</summary>
        private async Task SendFilteredNearbyAsync(LibFopSLop.Rlv.RlvOutgoingChat chat, int channel, CancellationToken cancellationToken)
        {
            foreach (var redirect in chat.RedirectChannels)
            {
                var parts = _client.Rlv.SplitRedirectedChat == true
                    ? SplitUtf8(chat.RedirectText, redirect > 0 ? MaxChatBytes : 255, ' ')
                    : [chat.RedirectText];
                foreach (var part in parts)
                {
                    await SendChannelReplyAsync(redirect, part, cancellationToken).ConfigureAwait(false);
                }
            }

            if (chat.Send == true)
            {
                await QueueChat(chat.Text, RlvClient.ToChatKind(chat.Volume), Guid.Empty, false, channel, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Sends a viewer reply to a script on a non-zero channel, the way the RestrainedLove API answers its queries.
        /// Unlike speech, a reply may be empty (a script still gets its listen event), and one that is too long is cut
        /// to what the channel carries: 1023 bytes on a positive channel, 255 on a negative one. Replies are shouted
        /// (100 m), as RLV viewers send them, so furniture and relays further than 20 m away still hear them.
        /// </summary>
        public Task SendChannelReplyAsync(int channel, string text, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(text);
            ArgumentOutOfRangeException.ThrowIfZero(channel);
            text = text.Replace("\0", string.Empty, StringComparison.Ordinal);
            text = TruncateUtf8(text, channel > 0 ? MaxChatBytes : 255);
            cancellationToken.ThrowIfCancellationRequested();
            return _client.GetActiveSession().SendChatAsync(text, NearbyChatKind.Shout, Guid.Empty, false, channel, false, cancellationToken);
        }

        /// <summary>
        /// Splits text into pieces of at most <paramref name="maximumBytes"/> UTF-8 bytes, each ending before the last
        /// <paramref name="separator"/> that fits (the separator itself is dropped), or cut at the limit when a piece
        /// has none (llstring.cpp utf8str_split).
        /// </summary>
        internal static List<string> SplitUtf8(string text, int maximumBytes, char separator)
        {
            var parts = new List<string>();
            var rest = text;
            while (rest.Length != 0)
            {
                var piece = TruncateUtf8(rest, maximumBytes);
                if (piece.Length < rest.Length)
                {
                    // Look for the separator at or before the first character that did not fit
                    var cut = rest.LastIndexOf(separator, piece.Length);
                    if (cut > 0)
                    {
                        piece = rest[..cut];
                    }
                }

                parts.Add(piece);
                rest = rest[piece.Length..];
                if (rest.Length != 0 && rest[0] == separator)
                {
                    rest = rest[1..];
                }
            }

            return parts;
        }

        internal static string TruncateUtf8(string text, int maximumBytes)
        {
            if (Encoding.UTF8.GetByteCount(text) <= maximumBytes)
            {
                return text;
            }

            var bytes = 0;
            var length = 0;
            foreach (var rune in text.EnumerateRunes())
            {
                var size = rune.Utf8SequenceLength;
                if (bytes + size > maximumBytes)
                {
                    break;
                }

                bytes += size;
                length += rune.Utf16SequenceLength;
            }

            return text[..length];
        }

        /// <summary>Sends the viewer's empty CHAT_TYPE_START/STOP row, suppressing a repeated state.</summary>
        /// <remarks>Under RLV <c>@redirchat</c> no typing start is sent.</remarks>
        /// <param name="animate">False leaves out the typing animation (PlayTypingAnim); others still see the typing state.</param>
        public Task SendTypingAsync(bool typing, CancellationToken cancellationToken = default, bool animate = true)
        {
            if (typing == true && _client.Rlv.PermitsTypingStart() == false)
            {
                return Task.CompletedTask;
            }

            return GetConnectedSession().SendTypingAsync(typing, animate, cancellationToken);
        }

        internal Task QueueChat(string text, NearbyChatKind kind, Guid target, bool conference, CancellationToken cancellationToken)
        {
            return QueueChat(text, kind, target, conference, channel: 0, cancellationToken);
        }

        internal Task QueueChat(string text, NearbyChatKind kind, Guid target, bool conference, bool offline, CancellationToken cancellationToken)
        {
            return QueueChat(text, kind, target, conference, channel: 0, offline, cancellationToken);
        }

        internal Task QueueChat(string text, NearbyChatKind kind, Guid target, bool conference, int channel, CancellationToken cancellationToken)
        {
            return QueueChat(text, kind, target, conference, channel, false, cancellationToken);
        }

        internal Task QueueChat(string text, NearbyChatKind kind, Guid target, bool conference, int channel, bool offline, CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(text);
            if (text.Contains('\0') || Encoding.UTF8.GetByteCount(text) > MaxChatBytes)
            {
                throw new ArgumentException("Chat must contain no NUL and fit in 1023 UTF-8 bytes.", nameof(text));
            }

            cancellationToken.ThrowIfCancellationRequested();
            var session = _client.GetActiveSession();
            session.AnimatesSpeech = AnimatesSpeech;
            return session.SendChatAsync(text, kind, target, conference, channel, offline, cancellationToken);
        }
    }
}
