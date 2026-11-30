using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>One chat-server history row; entries arrive oldest to newest.</summary>
    public sealed record ConferenceHistoryEntry(Guid FromId, string From, string Text, int Time);

    public sealed record ConferenceHistoryReceivedEvent(Guid SessionId, IReadOnlyList<ConferenceHistoryEntry> Entries) : ClientEvent;

    /// <summary>The accept-invitation reply body carries the session's speaker state; the viewer seeds its speaker manager from it.</summary>
    public sealed record ConferenceInvitationAcceptedEvent(Guid SessionId, LlsdXml.Value? Speakers) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private readonly string _accountName;
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource<Guid>> _conferenceStarts = new();
        private readonly ConcurrentDictionary<Guid, ConferenceState> _conferences = new();
        private readonly ConcurrentDictionary<Guid, Guid> _teleportOffers = new();

        public Guid AgentId => _login!.Agent;

        public Task SetInstantMessageTypingAsync(Guid target, bool typing, CancellationToken token)
        {
            return QueueGroupInstantAsync(target, SimMessages.DirectConversation(AgentId, target), typing ? InstantDialog.TypingStart : InstantDialog.TypingStop, _accountName, "typing", token);
        }

        public Task SendTeleportMessageAsync(Guid target, string text, CancellationToken token)
        {
            return QueueGroupInstantAsync(target, Guid.Empty, InstantDialog.TeleportRequest, _accountName, text, token);
        }

        public Task OfferTeleportAsync(Guid target, string text, CancellationToken token)
        {
            return OfferTeleportAsync([target], text, appendSlurl: true, token);
        }

        public Task OfferTeleportAsync(IReadOnlyList<Guid> targets, string text, bool appendSlurl, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(targets);
            ArgumentNullException.ThrowIfNull(text);
            var fullText = text;
            if (appendSlurl == true)
            {
                var slurl = CurrentLocationSlurl();
                if (slurl.Length > 0)
                {
                    fullText = text + "\r\n" + slurl;
                }
            }
            if (fullText.Contains('\0') == true || System.Text.Encoding.UTF8.GetByteCount(fullText) > 254)
            {
                throw new ArgumentException("The lure text plus SLURL must contain no NUL and fit the one-byte message field.", nameof(text));
            }

            var login = _login!;
            return QueueGroupPacketAsync(MessageId.StartLure, SimMessages.StartLure(login.Agent, login.Session, targets, fullText), token);
        }

        private string CurrentLocationSlurl()
        {
            if (_login is null || _avatarPosition is not { } position || _regionName.Length == 0)
            {
                return string.Empty;
            }

            var x = Math.Clamp((int)MathF.Floor(position.X), 0, 255);
            var y = Math.Clamp((int)MathF.Floor(position.Y), 0, 255);
            var z = Math.Max(0, (int)MathF.Floor(position.Z));
            return $"secondlife://{Uri.EscapeDataString(_regionName)}/{x}/{y}/{z}";
        }

        public async Task DeclineTeleportOfferAsync(Guid id, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (_teleportOffers.TryRemove(id, out var sender) == false)
            {
                throw new InvalidOperationException("The teleport offer is not pending.");
            }

            await QueueGroupInstantAsync(sender, id, InstantDialog.TeleportDeclined, _accountName, string.Empty, token).ConfigureAwait(false);
        }

        public Task RequestOfflineMessagesAsync(CancellationToken token)
        {
            var login = _login!;
            return QueueGroupPacketAsync(MessageId.RetrieveInstantMessages, SimMessages.Logout(login.Agent, login.Session), token);
        }

        public async Task LeaveConferenceAsync(Guid id, CancellationToken token)
        {
            if (_conferences.TryUpdate(id, ConferenceState.Leaving, ConferenceState.Joined) == false)
            {
                throw new ConferenceException("ConferenceNotJoined");
            }

            try
            {
                await QueueGroupInstantAsync(id, id, InstantDialog.SessionLeave, _accountName, string.Empty, token).ConfigureAwait(false);
                _conferences.TryRemove(new KeyValuePair<Guid, ConferenceState>(id, ConferenceState.Leaving));
            }
            finally
            {
                _conferences.TryUpdate(id, ConferenceState.Joined, ConferenceState.Leaving);
            }
        }

        public async Task<Guid> StartConferenceAsync(Guid[] invitees, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(invitees);
            if (invitees.Length == 0)
            {
                throw new ConferenceException("ConferenceInviteesRequired");
            }

            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token);
            await _queueReady.Task.WaitAsync(TimeSpan.FromSeconds(35), stop.Token).ConfigureAwait(false);
            if (!_eventQueueReady)
            {
                throw new ConferenceException("ConferenceEventQueueUnavailable");
            }

            var temporaryId = Guid.NewGuid();
            var reply = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
            _conferenceStarts[temporaryId] = reply;
            try
            {
                var fields = new Dictionary<string, LlsdXml.Value>
                {
                    ["params"] = new LlsdXml.Array(invitees.Select(id => (LlsdXml.Value)new LlsdXml.Scalar<Guid>(id)).ToArray()),
                    ["alt_params"] = VoiceServerTypes(),
                };
                try
                {
                    await PostConferenceAsync("start conference", temporaryId, fields, stop.Token).ConfigureAwait(false);
                }
                catch (GridException error) when (error.HttpStatus == 400)
                {
                    // The viewer falls back to the deprecated IM conference start on a 400 (llimview.cpp:456-470).
                    var bucket = new byte[invitees.Length * 16];
                    for (var index = 0; index < invitees.Length; index++)
                    {
                        invitees[index].TryWriteBytes(bucket.AsSpan(index * 16, 16), bigEndian: true, out _);
                    }

                    await QueueGroupInstantAsync(invitees[0], temporaryId, InstantDialog.SessionConferenceStart, _accountName,
                        string.Empty, bucket, stop.Token).ConfigureAwait(false);
                    return temporaryId;
                }

                return await reply.Task.WaitAsync(TimeSpan.FromSeconds(20), stop.Token).ConfigureAwait(false);
            }
            finally
            {
                _conferenceStarts.TryRemove(temporaryId, out _);
            }
        }

        /// <summary>Starts a WebRTC-style p2p voice session; HTTP 400 means the target session does not exist.</summary>
        public async Task<Guid> StartP2PVoiceAsync(Guid otherParticipant, string voiceServerType, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(otherParticipant, Guid.Empty);
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token);
            var sessionId = Guid.NewGuid();
            var fields = new Dictionary<string, LlsdXml.Value>
            {
                ["params"] = new LlsdXml.Scalar<Guid>(otherParticipant),
                ["alt_params"] = VoiceServerTypes(voiceServerType),
            };
            try
            {
                await PostConferenceAsync("start p2p voice", sessionId, fields, stop.Token).ConfigureAwait(false);
            }
            catch (GridException error) when (error.HttpStatus == 400)
            {
                throw new ConferenceException("SessionDoesNotExist");
            }

            return sessionId;
        }

        public Task InviteToConferenceAsync(Guid sessionId, IReadOnlyList<Guid> invitees, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(invitees);
            if (invitees.Count == 0)
            {
                throw new ArgumentException("At least one invitee is required.", nameof(invitees));
            }

            var fields = new Dictionary<string, LlsdXml.Value>
            {
                ["params"] = new LlsdXml.Array(invitees.Select(id => (LlsdXml.Value)new LlsdXml.Scalar<Guid>(id)).ToArray()),
            };
            return PostConferenceAsync("invite", sessionId, fields, token);
        }

        public Task MuteConferenceSpeakerAsync(Guid sessionId, Guid speakerId, bool? muteText, bool? muteVoice, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(speakerId, Guid.Empty);
            if (muteText is null && muteVoice is null)
            {
                throw new ArgumentException("Supply at least one mute channel.", nameof(muteText));
            }

            var muteInfo = new Dictionary<string, LlsdXml.Value>();
            if (muteText is { } text)
            {
                muteInfo["text"] = new LlsdXml.Scalar<bool>(text);
            }
            if (muteVoice is { } voice)
            {
                muteInfo["voice"] = new LlsdXml.Scalar<bool>(voice);
            }

            var fields = new Dictionary<string, LlsdXml.Value>
            {
                ["params"] = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                {
                    ["agent_id"] = new LlsdXml.Scalar<Guid>(speakerId),
                    ["mute_info"] = new LlsdXml.Map(muteInfo),
                }),
            };
            return PostConferenceAsync("mute update", sessionId, fields, token);
        }

        public Task UpdateConferenceModerationAsync(Guid sessionId, bool disallowVoice, CancellationToken token)
        {
            var fields = new Dictionary<string, LlsdXml.Value>
            {
                ["params"] = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                {
                    ["update_info"] = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                    {
                        ["moderated_mode"] = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                        {
                            ["voice"] = new LlsdXml.Scalar<bool>(disallowVoice),
                        }),
                    }),
                }),
            };
            return PostConferenceAsync("session update", sessionId, fields, token);
        }

        public Task DeclineConferenceAsync(Guid sessionId, bool p2pVoice, CancellationToken token)
        {
            var fields = new Dictionary<string, LlsdXml.Value>();
            return PostConferenceAsync(p2pVoice == true ? "decline p2p voice" : "decline invitation", sessionId, fields, token);
        }

        /// <summary>Fetches chat-server history; entries are ordered oldest to newest as the viewer assumes.</summary>
        public async Task<IReadOnlyList<ConferenceHistoryEntry>> FetchConferenceHistoryAsync(Guid sessionId, CancellationToken token)
        {
            var fields = new Dictionary<string, LlsdXml.Value>();
            var response = await PostConferenceAsync("fetch history", sessionId, fields, token).ConfigureAwait(false);
            var entries = new List<ConferenceHistoryEntry>();
            if (response.Body.Length > 0)
            {
                var document = response.ReadLlsdXml();
                if (document is LlsdXml.Array array)
                {
                    foreach (var item in array.Items)
                    {
                        if (item is not LlsdXml.Map map)
                        {
                            continue;
                        }

                        var fromId = InventoryAis.Field(map, "from_id") is LlsdXml.Scalar<Guid> id ? id.Data : Guid.Empty;
                        var text = InventoryAis.Field(map, "message") is LlsdXml.Scalar<string> message ? message.Data : string.Empty;
                        var from = InventoryAis.Field(map, "from") is LlsdXml.Scalar<string> name ? name.Data : string.Empty;
                        var time = InventoryAis.Field(map, "time") switch
                        {
                            LlsdXml.Scalar<int> number => number.Data,
                            LlsdXml.Scalar<double> real => (int)real.Data,
                            _ => 0,
                        };
                        entries.Add(new ConferenceHistoryEntry(fromId, from, text, time));
                    }
                }
            }

            _events.TryWrite(new ConferenceHistoryReceivedEvent(sessionId, entries.AsReadOnly()));
            return entries.AsReadOnly();
        }

        private static LlsdXml.Map VoiceServerTypes(string voiceServerType = "webrtc")
        {
            return new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["voice_server_type"] = new LlsdXml.Scalar<string>(voiceServerType),
            });
        }

        public async Task AcceptConferenceAsync(Guid id, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!_conferences.TryUpdate(id, ConferenceState.Accepting, ConferenceState.Invited))
            {
                throw new ConferenceException("ConferenceInvitationNotPending");
            }

            try
            {
                var response = await PostConferenceAsync("accept invitation", id, new Dictionary<string, LlsdXml.Value>(), token).ConfigureAwait(false);
                LlsdXml.Value? speakers = null;
                if (response.Body.Length > 0)
                {
                    try
                    {
                        speakers = response.ReadLlsdXml();
                    }
                    catch (System.Xml.XmlException)
                    {
                    }
                }

                _events.TryWrite(new ConferenceInvitationAcceptedEvent(id, speakers));
                if (!_conferences.TryUpdate(id, ConferenceState.Joined, ConferenceState.Accepting))
                {
                    throw new ConferenceException("ConferenceClosed");
                }
            }
            finally
            {
                _conferences.TryUpdate(id, ConferenceState.Invited, ConferenceState.Accepting);
            }
        }

        private Task<CapabilityResponse> PostConferenceAsync(string method, Guid id, Dictionary<string, LlsdXml.Value> fields, CancellationToken token)
        {
            fields.Add("method", new LlsdXml.Scalar<string>(method));
            fields.Add("session-id", new LlsdXml.Scalar<Guid>(id));
            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(fields)));
            return SendCapabilityAsync("ChatSessionRequest", HttpMethod.Post, token, body, LlsdXml.MediaType, null);
        }

        private uint? SendInstantMessage(SendChat request, LoginData login)
        {
            var target = request.Target;
            var groupSession = _groupChats.GetValueOrDefault(target);
            if (request.Conference && groupSession == Guid.Empty && (!_conferences.TryGetValue(target, out var state) || state != ConferenceState.Joined))
            {
                request.Completion.TrySetException(new ConferenceException("ConferenceNotJoined"));
                return null;
            }

            var dialog = request.Conference ? InstantDialog.SessionMessage : InstantDialog.Direct;
            var conversation = request.Conference ? target : SimMessages.DirectConversation(login.Agent, target);
            if (request.Conference && groupSession != Guid.Empty)
            {
                conversation = groupSession;
            }

            if (request.Conference == false && groupSession == Guid.Empty)
            {
                // LLIMModel::sendMessage auto-removes an agent mute for every heard IM dialog type.
                AutoRemoveMuteOnIm(target, login);
            }

            var name = Encoding.UTF8.GetByteCount(_accountName) < byte.MaxValue ? _accountName : string.Empty;
            var message = new SimInstantMessage(login.Agent, target, conversation, dialog, name, request.Text, false)
            {
                // The viewer marks a direct IM to a known offline friend as offline even if the caller did not.
                IsOffline = request.Offline || (request.Conference == false && _buddies.TryGetValue(target, out var buddy) && buddy.Online == false),
            };
            return _circuit.Send(MessageId.ImprovedInstantMessage, SimMessages.InstantMessage(login.Agent, login.Session, message), true, true, Now);
        }

        private void PublishInstantMessage(byte[] body, Guid ownAgent, ulong regionHandle)
        {
            if (!SimMessages.TryReadInstantMessage(body, out var message, out var bucket, out var metadataBytes))
            {
                return;
            }

            var metadata = DecodeImMetadata(metadataBytes);
            var (noticeId, noticeData) = ReadImNotice(metadata);

            if (message.Sender == Guid.Empty)
            {
                if (message.Recipient == ownAgent
                    && message.Dialog is InstantDialog.Direct or InstantDialog.MessageBox or InstantDialog.ConsoleAndChatHistory or InstantDialog.GotoUrl)
                {
                    _events.TryWrite(new SystemInstantMessageEvent(Guid.Empty, message.SenderName, message.Text, message.Dialog, false));
                }

                return;
            }
            if (message.Recipient == Guid.Empty && message.FromGroup == false
                && message.Dialog is InstantDialog.Direct or InstantDialog.MessageBox or InstantDialog.ConsoleAndChatHistory or InstantDialog.GotoUrl)
            {
                _events.TryWrite(new SystemInstantMessageEvent(message.Sender, message.SenderName, message.Text, message.Dialog, true));
                return;
            }

            var objectMessage = message.Dialog is InstantDialog.ObjectMessage or InstantDialog.ObjectAlert;
            var textMessage = objectMessage || message.Dialog is InstantDialog.Direct or InstantDialog.SessionMessage or InstantDialog.TypingStart or InstantDialog.TypingStop;
            if (textMessage == true
                && (IsMuted(message.Sender, message.SenderName, ObjectMuteFlags.DontMuteTextChat) == true
                    || (objectMessage == true && IsMuted(message.Conversation, null, ObjectMuteFlags.DontMuteTextChat) == true)))
            {
                return;
            }

            if (message.Dialog == InstantDialog.GroupInvitation)
            {
                SendDoNotDisturbReply(message, ownAgent, Guid.Empty, false);
                // The viewer suppresses invitations from muted groups or senders after sending any DND auto-response.
                if (IsMuted(message.Sender, message.SenderName, ObjectMuteFlags.DontMuteTextChat) == false)
                {
                    PublishGroupInvitation(message, bucket, ownAgent);
                }
            }
            else if (message.Dialog is InstantDialog.GroupNotice or InstantDialog.GroupNoticeRequested)
            {
                PublishGroupNotice(message, bucket);
            }
            else if (message.Dialog == InstantDialog.Direct && !message.FromGroup && message.Recipient == ownAgent)
            {
                if (message.IsOffline == false)
                {
                    SendDoNotDisturbReply(message, ownAgent, message.Conversation, true);
                }

                _events.TryWrite(new InstantMessageReceivedEvent(message.Sender, message.SenderName, message.Text)
                {
                    IsOffline = message.IsOffline,
                    SentAt = message.SentAt,
                    Metadata = metadata,
                    NoticeId = noticeId,
                    NoticeData = noticeData,
                });
            }
            else if (message.Dialog is InstantDialog.SessionInvite or InstantDialog.SessionConferenceStart)
            {
                PublishLegacySessionInvite(message);
            }
            else if (message.Dialog == InstantDialog.SessionMessage)
            {
                var group = _groupChats.FirstOrDefault(pair => pair.Value == message.Conversation).Key;
                if (group != Guid.Empty)
                {
                    _events.TryWrite(new GroupChatMessageEvent(group, message.Sender, message.SenderName, message.Text));
                }
                else if (_conferences.TryGetValue(message.Conversation, out var state) && state != ConferenceState.Invited)
                {
                    _events.TryWrite(new ConferenceMessageReceivedEvent(message.Conversation, message.Sender, message.SenderName, message.Text));
                }
            }
            else if (message.Recipient == ownAgent)
            {
                PublishResidentInstantMessage(message, bucket, regionHandle, metadata, noticeId, noticeData);
            }
        }

        private static LlsdXml.Value? DecodeImMetadata(ReadOnlySpan<byte> metadata)
        {
            if (metadata.IsEmpty == true)
            {
                return null;
            }

            try
            {
                return LlsdBinary.Read(metadata);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static (string? NoticeId, LlsdXml.Value? NoticeData) ReadImNotice(LlsdXml.Value? metadata)
        {
            if (metadata is not LlsdXml.Map map || map.Entries.GetValueOrDefault("notice") is not LlsdXml.Map notice)
            {
                return (null, null);
            }

            var id = notice.Entries.GetValueOrDefault("id") switch
            {
                LlsdXml.Scalar<string> text => text.Data,
                _ => null,
            };
            return (id, notice.Entries.GetValueOrDefault("data"));
        }

        private void SendOnlineNotification(Guid fromAgent)
        {
            if (_login is not { } login || _ready == false || _closing == true || fromAgent == Guid.Empty)
            {
                return;
            }

            var body = SimMessages.GenericMessage(login.Agent, login.Session, "requestonlinenotification",
                [fromAgent.ToString("D")]);
            var sequence = _circuit.Send(MessageId.GenericMessage, body, reliable: true, zeroCode: true, Now);
            _chatInFlight.Add(sequence);
        }

        /// <summary>
        /// Sends the viewer's forced offer decline: a one-byte empty bucket and the paired declined dialog to the sender.
        /// </summary>
        private void DeclineInventoryOffer(SimInstantMessage message, InstantDialog dialog)
        {
            if (_login is not { } login || message.Sender == Guid.Empty || message.Conversation == Guid.Empty)
            {
                return;
            }

            var reply = new SimInstantMessage(login.Agent, message.Sender, message.Conversation, dialog, _accountName, string.Empty, false);
            var sequence = _circuit.Send(MessageId.ImprovedInstantMessage, SimMessages.InstantMessage(login.Agent, login.Session, reply), reliable: true,
                zeroCode: true, Now);
            _chatInFlight.Add(sequence);
        }

        /// <summary>
        /// Applies the viewer's lure access rules to the login access max and preferred maturity. A blocked region is
        /// auto-declined; a lower preference than the destination rating is reported for the caller to raise.
        /// </summary>
        private (bool Blocked, bool RequiresMaturityIncrease) EvaluateLureAccess(byte regionAccess)
        {
            var accessMax = MaturityValue(_login?.AgentAccessMax);
            var preferred = MaturityValue(_login?.AgentRegionAccess);
            var isTeen = accessMax < 21;
            var isAdult = accessMax >= 42;
            return regionAccess switch
            {
                21 => (isTeen, isTeen == false && preferred < 21),
                42 => (isAdult == false, isAdult && preferred < 42),
                _ => (false, false),
            };
        }

        private static int MaturityValue(string? access)
        {
            return access is { Length: > 0 } text ? text[0] switch
            {
                'A' => 42,
                'M' => 21,
                'P' => 13,
                _ => 0,
            } : 0;
        }

        private async Task AutoAcceptGodlikeLureAsync(Guid lureId)
        {
            try
            {
                await TeleportToLureAsync(lureId, TeleportFlags.ViaGodlikeLure | TeleportFlags.DisableCancel, _stopToken)
                    .ConfigureAwait(false);
            }
            catch (Exception)
            {
                // A refused or cancelled handoff is reported through the teleport events; the IM handler must not throw.
            }
        }

        private void SendLureReply(SimInstantMessage message, InstantDialog dialog, string text)
        {
            if (_login is not { } login || message.Sender == Guid.Empty || message.Conversation == Guid.Empty)
            {
                return;
            }

            var reply = new SimInstantMessage(login.Agent, message.Sender, message.Conversation, dialog, _accountName, text, false);
            var sequence = _circuit.Send(MessageId.ImprovedInstantMessage, SimMessages.InstantMessage(login.Agent, login.Session, reply), reliable: true,
                zeroCode: true, Now);
            _chatInFlight.Add(sequence);
        }

        private void PublishResidentInstantMessage(SimInstantMessage message, ReadOnlySpan<byte> bucket, ulong regionHandle,
            LlsdXml.Value? metadata, string? noticeId, LlsdXml.Value? noticeData)
        {
            switch (message.Dialog)
            {
                case InstantDialog.InventoryOffered when bucket.Length == 17:
                    if (IsMuted(message.Sender, message.SenderName, ObjectMuteFlags.DontMuteTextChat) == true)
                    {
                        DeclineInventoryOffer(message, InstantDialog.InventoryDeclined);
                        break;
                    }
                    SendDoNotDisturbReply(message, AgentId, Guid.Empty, false);
                    PublishInventoryOffer(message, bucket[0], new Guid(bucket[1..], bigEndian: true), message.Text);
                    break;
                case InstantDialog.TaskInventoryOffered when bucket.Length == 1:
                    // Muted senders and objects, and Do Not Disturb, force the viewer's task-offer decline.
                    if (IsMuted(message.Sender, message.SenderName, ObjectMuteFlags.DontMuteTextChat) == true
                        || IsMuted(message.Conversation, null, ObjectMuteFlags.DontMuteTextChat) == true || _doNotDisturb == true)
                    {
                        DeclineInventoryOffer(message, InstantDialog.TaskInventoryDeclined);
                        break;
                    }
                    SendDoNotDisturbReply(message, AgentId, Guid.Empty, false);
                    PublishInventoryOffer(message, bucket[0], null, message.Text);
                    break;
                case InstantDialog.InventoryAccepted or InstantDialog.InventoryDeclined when message.Conversation != Guid.Empty:
                    _events.TryWrite(new InventoryOfferResponseEvent(message.Sender, message.Conversation, message.Dialog == InstantDialog.InventoryAccepted));
                    break;
                case InstantDialog.FriendshipOffered when message.FromGroup == false:
                    if (IsMuted(message.Sender, message.SenderName, ObjectMuteFlags.DontMuteTextChat) == true)
                    {
                        DeclineMutedFriendshipOffer(message, regionHandle);
                        break;
                    }
                    SendDoNotDisturbReply(message, AgentId, Guid.Empty, false);
                    PublishFriendshipOffer(message, regionHandle);
                    break;
                case InstantDialog.FriendshipAccepted when message.FromGroup == false:
                    FormFriendship(message.Sender);
                    SendOnlineNotification(message.Sender);
                    _events.TryWrite(new FriendshipAcceptedEvent(message.Sender, message.SenderName));
                    break;
                case InstantDialog.FriendshipDeclinedDeprecated when message.FromGroup == false:
                    if (message.Conversation != Guid.Empty)
                    {
                        _friendshipOffers.TryRemove(message.Conversation, out _);
                    }

                    _events.TryWrite(new FriendshipDeclinedEvent(message.Sender, message.SenderName));
                    break;
                case InstantDialog.TypingStart or InstantDialog.TypingStop when message.FromGroup == false && message.IsOffline == false:
                    _events.TryWrite(new InstantMessageTypingEvent(message.Sender, message.SenderName, message.Dialog == InstantDialog.TypingStart));
                    break;
                case InstantDialog.ObjectMessage or InstantDialog.ObjectAlert:
                    Guid? objectId = message.Dialog == InstantDialog.ObjectMessage && message.Conversation != Guid.Empty ? message.Conversation : null;
                    // The viewer reads the bucket with ll_safe_string(..., size - 1): it ends at the first NUL.
                    var slurlBytes = bucket;
                    var terminator = slurlBytes.IndexOf((byte)0);
                    if (terminator >= 0)
                    {
                        slurlBytes = slurlBytes[..terminator];
                    }

                    var slurl = System.Text.Encoding.UTF8.GetString(slurlBytes);
                    _events.TryWrite(new ObjectInstantMessageEvent(objectId, message.Sender, message.FromGroup, message.SenderName, message.Text,
                        message.Dialog == InstantDialog.ObjectAlert)
                    {
                        Slurl = slurl,
                        Metadata = metadata,
                        NoticeId = noticeId,
                        NoticeData = noticeData,
                    });
                    break;
                case InstantDialog.DoNotDisturb:
                    _events.TryWrite(new DoNotDisturbMessageEvent(message.Sender, message.SenderName, message.Text));
                    break;
                case InstantDialog.MessageBox or InstantDialog.ConsoleAndChatHistory:
                    _events.TryWrite(new InstantMessageNoticeEvent(message.Sender, message.SenderName, message.Conversation,
                        message.Dialog, message.Text, string.Empty));
                    break;
                case InstantDialog.GotoUrl:
                    var urlBytes = bucket.Length > 0 && bucket[^1] == 0 ? bucket[..^1] : bucket;
                    var url = System.Text.Encoding.UTF8.GetString(urlBytes);
                    _events.TryWrite(new InstantMessageNoticeEvent(message.Sender, message.SenderName, message.Conversation,
                        message.Dialog, message.Text, url));
                    break;
                case InstantDialog.GodlikeTeleportOffer when message.Conversation != Guid.Empty:
                    // The viewer's godlike branch has no mute filter: an unparseable bucket is still force-accepted.
                    var godlikeLure = SimMessages.TryReadLureBucket(bucket, out var godlikeBucket);
                    var (godlikeBlocked, godlikeMaturity) = godlikeLure
                        ? EvaluateLureAccess(godlikeBucket.RegionAccess)
                        : (false, false);
                    if (godlikeLure == true && godlikeBlocked == true)
                    {
                        SendLureReply(message, InstantDialog.Direct, "The Resident cannot visit this region.");
                        SendLureReply(message, InstantDialog.TeleportDeclined, string.Empty);
                        _events.TryWrite(new TeleportLureBlockedEvent(message.Sender, message.SenderName, message.Conversation,
                            godlikeBucket.RegionHandle, godlikeBucket.RegionAccess));
                        break;
                    }

                    _events.TryWrite(new TeleportMessageEvent(message.Sender, message.SenderName, message.Conversation,
                        TeleportMessageKind.Offer, message.Text)
                    {
                        RegionHandle = godlikeLure ? godlikeBucket.RegionHandle : 0,
                        RegionPosition = godlikeLure ? godlikeBucket.Position : null,
                        LookAt = godlikeLure ? godlikeBucket.LookAt : null,
                        RegionAccess = godlikeLure ? godlikeBucket.RegionAccess : null,
                        RequiresMaturityIncrease = godlikeMaturity,
                        Godlike = true,
                    });
                    if (godlikeMaturity == false)
                    {
                        // The viewer force-accepts a godlike lure and sends TeleportLureRequest with
                        // TELEPORT_FLAGS_VIA_GODLIKE_LURE | TELEPORT_FLAGS_DISABLE_CANCEL (llagent.cpp:4390-4421).
                        _ = AutoAcceptGodlikeLureAsync(message.Conversation);
                    }

                    break;
                case InstantDialog.TeleportOffer when message.Conversation != Guid.Empty && _teleportOffers.Count < 128:
                    if (IsMuted(message.Sender, message.SenderName, ObjectMuteFlags.DontMuteTextChat) == true)
                    {
                        break;
                    }
                    SendDoNotDisturbReply(message, AgentId, Guid.Empty, false);
                    var hasLure = SimMessages.TryReadLureBucket(bucket, out var lure);
                    var (blocked, maturityIncrease) = hasLure ? EvaluateLureAccess(lure.RegionAccess) : (false, false);
                    if (blocked == true)
                    {
                        SendLureReply(message, InstantDialog.Direct, "The Resident cannot visit this region.");
                        SendLureReply(message, InstantDialog.TeleportDeclined, string.Empty);
                        _events.TryWrite(new TeleportLureBlockedEvent(message.Sender, message.SenderName, message.Conversation, lure.RegionHandle,
                            lure.RegionAccess));
                        break;
                    }
                    if (_teleportOffers.TryAdd(message.Conversation, message.Sender))
                    {
                        _events.TryWrite(new TeleportMessageEvent(message.Sender, message.SenderName, message.Conversation, TeleportMessageKind.Offer, message.Text)
                        {
                            RegionHandle = hasLure ? lure.RegionHandle : 0,
                            RegionPosition = hasLure ? lure.Position : null,
                            LookAt = hasLure ? lure.LookAt : null,
                            RegionAccess = hasLure ? lure.RegionAccess : null,
                            RequiresMaturityIncrease = maturityIncrease,
                        });
                    }

                    break;
                case InstantDialog.TeleportRequest:
                    if (IsMuted(message.Sender, message.SenderName, ObjectMuteFlags.DontMuteTextChat) == true)
                    {
                        break;
                    }
                    SendDoNotDisturbReply(message, AgentId, Guid.Empty, false);
                    _events.TryWrite(new TeleportMessageEvent(message.Sender, message.SenderName, message.Conversation, TeleportMessageKind.Request, message.Text));
                    break;
                case InstantDialog.TeleportDeclined:
                    _events.TryWrite(new TeleportMessageEvent(message.Sender, message.SenderName, message.Conversation, TeleportMessageKind.Declined, message.Text));
                    break;
                case InstantDialog.TeleportAccepted:
                    _teleportOffers.TryRemove(message.Conversation, out _);
                    _events.TryWrite(new TeleportMessageEvent(message.Sender, message.SenderName, message.Conversation, TeleportMessageKind.Accepted, message.Text));
                    break;
            }
        }

        private void HandleConversationEvent(SimulatorQueueMessage message)
        {
            if (message.Body is not LlsdXml.Map body)
            {
                return;
            }

            switch (message.Name)
            {
                case "ChatterBoxSessionStartReply":
                    var temporaryId = ConversationId(body, "temp_session_id");
                    var sessionId = ConversationId(body, "session_id");
                    var success = body.Entries.GetValueOrDefault("success") is LlsdXml.Scalar<bool> { Data: true };
                    if (CompleteGroupStart(temporaryId, sessionId, success))
                    {
                        break;
                    }

                    if (!_conferenceStarts.TryGetValue(temporaryId, out var start))
                    {
                        break;
                    }

                    if (success && sessionId != Guid.Empty)
                    {
                        _conferences[sessionId] = ConferenceState.Joined;
                        start.TrySetResult(sessionId);
                    }
                    else
                    {
                        start.TrySetException(new ConferenceException("ConferenceStartRejected"));
                    }

                    break;
                case "ChatterBoxInvitation":
                    PublishConferenceInvitation(body);
                    break;
                case "ForceCloseChatterBoxSession":
                    var closed = ConversationId(body, "session_id");
                    _conferences.TryRemove(closed, out _);
                    foreach (var group in _groupChats.Where(pair => pair.Value == closed))
                    {
                        _groupChats.TryRemove(group);
                    }

                    break;
                case "AgentGroupDataUpdate":
                    PublishGroupMembership(body);
                    break;
                case "AgentDropGroup":
                    PublishGroupMembershipEnded(body);
                    break;
            }
        }

        private void PublishConferenceInvitation(LlsdXml.Map body)
        {
            var id = ConversationId(body, "session_id");
            string? text = null;
            if (body.Entries.GetValueOrDefault("instantmessage") is LlsdXml.Map instant && instant.Entries.GetValueOrDefault("message_params") is LlsdXml.Map parameters)
            {
                body = parameters;
                id = ConversationId(body, "id");
                text = ConversationText(body, "message");
            }
            else if (!body.Entries.ContainsKey("immediate"))
            {
                return;
            }

            var sender = ConversationId(body, "from_id");
            if (id == Guid.Empty || sender == Guid.Empty || sender == AgentId || !_conferences.TryAdd(id, ConferenceState.Invited))
            {
                return;
            }

            _events.TryWrite(new ConferenceInvitationEvent(id, sender, ConversationText(body, "from_name") ?? string.Empty, text));
        }

        /// <summary>
        /// Handles the legacy IM session invitation that the viewer shows as an ad-hoc conference invite
        /// (IM_SESSION_INVITE/IM_SESSION_CONFERENCE_START in llimprocessing.cpp). A group session id belongs to group chat,
        /// which arrives as GroupChatStart instead, so it is ignored here.
        /// </summary>
        private void PublishLegacySessionInvite(SimInstantMessage message)
        {
            if (message.Conversation == Guid.Empty || message.Sender == AgentId)
            {
                return;
            }

            if (_groupChats.Any(pair => pair.Value == message.Conversation) == true)
            {
                return;
            }

            if (_conferences.TryGetValue(message.Conversation, out var state) == true)
            {
                if (state == ConferenceState.Invited && message.Dialog == InstantDialog.SessionConferenceStart)
                {
                    _conferences.TryUpdate(message.Conversation, ConferenceState.Joined, ConferenceState.Invited);
                }

                return;
            }

            if (_conferences.TryAdd(message.Conversation, ConferenceState.Invited) == false)
            {
                return;
            }

            _events.TryWrite(new ConferenceInvitationEvent(message.Conversation, message.Sender, message.SenderName,
                string.IsNullOrEmpty(message.Text) ? null : message.Text));
        }

        private static Guid ConversationId(LlsdXml.Map map, string key)
        {
            if (map.Entries.GetValueOrDefault(key) is LlsdXml.Scalar<Guid> uuid)
            {
                return uuid.Data;
            }

            return Guid.TryParse(ConversationText(map, key), out var id) ? id : Guid.Empty;
        }

        private static string? ConversationText(LlsdXml.Map map, string key)
        {
            return (map.Entries.GetValueOrDefault(key) as LlsdXml.Scalar<string>)?.Data;
        }

        private static int ConversationInt(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<int> value => value.Data,
                LlsdXml.Scalar<string> value when int.TryParse(value.Data, out var parsed) => parsed,
                _ => 0,
            };
        }

        private static bool? ConversationBool(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<bool> value => value.Data,
                LlsdXml.Scalar<int> value => value.Data != 0,
                LlsdXml.Scalar<string> value when bool.TryParse(value.Data, out var parsed) => parsed,
                _ => null,
            };
        }

        private static ulong ConversationUInt64(LlsdXml.Map map, string key)
        {
            return map.Entries.GetValueOrDefault(key) switch
            {
                LlsdXml.Scalar<ulong> value => value.Data,
                LlsdXml.Scalar<long> value => unchecked((ulong)value.Data),
                LlsdXml.Scalar<int> value => unchecked((uint)value.Data),
                LlsdXml.Scalar<string> value when ulong.TryParse(value.Data, out var parsed) => parsed,
                LlsdXml.Scalar<string> value when ulong.TryParse(value.Data.AsSpan().TrimStart("0x"), System.Globalization.NumberStyles.HexNumber, null, out var hex) => hex,
                // ll_U64_from_sd reads eight network-order bytes (llsdutil.cpp:93-109).
                LlsdXml.Scalar<ReadOnlyMemory<byte>> { Data.Length: >= 8 } value => BinaryPrimitives.ReadUInt64BigEndian(value.Data.Span[..8]),
                _ => 0,
            };
        }

        private enum ConferenceState
        {
            Invited,
            Accepting,
            Joined,
            Leaving,
        }
    }
}
