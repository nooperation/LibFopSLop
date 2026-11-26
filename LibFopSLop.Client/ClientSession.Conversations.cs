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

        public Guid AgentId => _login!.Agent;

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
            var message = new SimInstantMessage(login.Agent, target, conversation, dialog, name, request.Text, false);
            return _circuit.Send(MessageId.ImprovedInstantMessage, SimMessages.InstantMessage(login.Agent, login.Session, message), true, true, Now);
        }

        private void PublishInstantMessage(byte[] body, Guid ownAgent)
        {
            if (!SimMessages.TryReadInstantMessage(body, out var message, out var bucket) || message.Sender == Guid.Empty)
            {
                return;
            }

            if (message.Dialog == InstantDialog.GroupInvitation)
            {
                PublishGroupInvitation(message, bucket, ownAgent);
            }
            else if (message.Dialog is InstantDialog.GroupNotice or InstantDialog.GroupNoticeRequested)
            {
                PublishGroupNotice(message, bucket);
            }
            else if (message.Dialog == InstantDialog.Direct && !message.FromGroup && message.Recipient == ownAgent)
            {
                _events.TryWrite(new InstantMessageReceivedEvent(message.Sender, message.SenderName, message.Text));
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

        private static Guid ConversationId(LlsdXml.Map map, string key)
        {
            if (map.Entries.GetValueOrDefault(key) is LlsdXml.Scalar<Guid> uuid)
            {
                return uuid.Data;
            }

            return Guid.TryParse(ConversationText(map, key), out var id) ? id : Guid.Empty;
        }

        private static string? ConversationText(LlsdXml.Map map, string key) => (map.Entries.GetValueOrDefault(key) as LlsdXml.Scalar<string>)?.Data;

        private enum ConferenceState
        {
            Invited,
            Accepting,
            Joined,
        }
    }
}
