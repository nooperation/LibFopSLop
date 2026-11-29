using System.Collections.Concurrent;
using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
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
                };
                await PostConferenceAsync("start conference", temporaryId, fields, stop.Token).ConfigureAwait(false);
                return await reply.Task.WaitAsync(TimeSpan.FromSeconds(20), stop.Token).ConfigureAwait(false);
            }
            finally
            {
                _conferenceStarts.TryRemove(temporaryId, out _);
            }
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
                await PostConferenceAsync("accept invitation", id, new Dictionary<string, LlsdXml.Value>(), token).ConfigureAwait(false);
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

            var name = Encoding.UTF8.GetByteCount(_accountName) < byte.MaxValue ? _accountName : string.Empty;
            var message = new SimInstantMessage(login.Agent, target, conversation, dialog, name, request.Text, false)
            {
                IsOffline = request.Offline,
            };
            return _circuit.Send(MessageId.ImprovedInstantMessage, SimMessages.InstantMessage(login.Agent, login.Session, message), true, true, Now);
        }

        private void PublishInstantMessage(byte[] body, Guid ownAgent, ulong regionHandle)
        {
            if (!SimMessages.TryReadInstantMessage(body, out var message, out var bucket))
            {
                return;
            }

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

                _events.TryWrite(new InstantMessageReceivedEvent(message.Sender, message.SenderName, message.Text) { IsOffline = message.IsOffline, SentAt = message.SentAt });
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
                PublishResidentInstantMessage(message, bucket, regionHandle);
            }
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

        private void PublishResidentInstantMessage(SimInstantMessage message, ReadOnlySpan<byte> bucket, ulong regionHandle)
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
                    _events.TryWrite(new ObjectInstantMessageEvent(objectId, message.Sender, message.FromGroup, message.SenderName, message.Text,
                        message.Dialog == InstantDialog.ObjectAlert));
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
