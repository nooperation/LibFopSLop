using System.Collections.Concurrent;
using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private readonly ConcurrentDictionary<Guid, GroupInvitationEvent> _groupInvitations = new();
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource<Guid>> _groupStarts = new();
        private readonly ConcurrentDictionary<Guid, Guid> _groupChats = new();
        private readonly ConcurrentDictionary<Guid, GroupRead> _groupReads = new();
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource<bool>> _groupLeaves = new();
        private readonly ConcurrentDictionary<Guid, GroupMembershipEvent> _groupMemberships = new();
        private volatile ActiveGroupEvent? _activeGroup;

        internal ActiveGroupEvent? ActiveGroup => _activeGroup;
        internal IReadOnlyList<GroupMembershipEvent> GroupMemberships => _groupMemberships.Values.ToArray();

        public bool IsGroupChatOpen(Guid group)
        {
            return _groupChats.ContainsKey(group);
        }

        public async Task LeaveGroupAsync(Guid group, CancellationToken token)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(GetRegionContext().Token, token);
            var reply = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_groupLeaves.TryAdd(group, reply))
            {
                throw new GroupException("GroupLeaveInProgress");
            }

            try
            {
                await QueueGroupCommandAsync(MessageId.LeaveGroupRequest, group, default, stop.Token).ConfigureAwait(false);
                if (!await reply.Task.WaitAsync(TimeSpan.FromSeconds(20), stop.Token).ConfigureAwait(false))
                {
                    throw new GroupException("GroupLeaveRejected");
                }
            }
            finally
            {
                _groupLeaves.TryRemove(group, out _);
            }
        }

        public async Task<IReadOnlyList<Guid>> GetGroupBansAsync(Guid group, CancellationToken token)
        {
            var reply = await SendCapabilityAsync("GroupAPIv1", HttpMethod.Get, token, null, null, $"?group_id={group:D}").ConfigureAwait(false);
            if (reply.ReadLlsdXml() is not LlsdXml.Map data || ConversationId(data, "group_id") != group || data.Entries.GetValueOrDefault("ban_list") is not LlsdXml.Map bans)
            {
                throw new GroupException("InvalidGroupBanList");
            }

            var ids = new List<Guid>(bans.Entries.Count);
            foreach (var entry in bans.Entries)
            {
                if (!Guid.TryParse(entry.Key, out var id) || id == Guid.Empty || entry.Value is not LlsdXml.Map)
                {
                    throw new GroupException("InvalidGroupBanEntry");
                }

                ids.Add(id);
            }

            return ids.AsReadOnly();
        }

        public async Task SetGroupBanAsync(Guid group, Guid agent, bool banned, CancellationToken token)
        {
            var fields = new Dictionary<string, LlsdXml.Value>
            {
                ["ban_action"] = new LlsdXml.Scalar<int>(banned ? 1 : 2),
                ["ban_ids"] = new LlsdXml.Array([new LlsdXml.Scalar<Guid>(agent)]),
            };
            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(fields)));
            await SendCapabilityAsync("GroupAPIv1", HttpMethod.Post, token, body, LlsdXml.MediaType, $"?group_id={group:D}").ConfigureAwait(false);
        }

        public Task SendGroupNoticeAsync(Guid group, string text, CancellationToken token)
        {
            return QueueGroupInstantAsync(group, Guid.Empty, InstantDialog.GroupNotice, _accountName, text, token);
        }

        private void PublishGroupNotice(SimInstantMessage message, ReadOnlySpan<byte> bucket)
        {
            var separator = message.Text.IndexOf('|');
            if (separator >= 0 && SimMessages.TryReadGroupNotice(bucket, out var group, out var attachment))
            {
                var notice = new GroupNoticeEvent(group, message.SenderName, message.Text[..separator], message.Text[(separator + 1)..], attachment);
                _events.TryWrite(message.Dialog == InstantDialog.GroupNoticeRequested ? new RequestedGroupNoticeEvent(notice) : notice);
                if (attachment == true)
                {
                    PublishInventoryOffer(message with { Dialog = InstantDialog.GroupNotice }, bucket[1], null, System.Text.Encoding.UTF8.GetString(bucket[18..^1]));
                }
            }
        }

        public Task InviteToGroupAsync(Guid group, Guid invitee, Guid role, CancellationToken token)
        {
            var login = _login!;
            return QueueGroupPacketAsync(MessageId.InviteGroupRequest, SimMessages.InviteGroup(login.Agent, login.Session, group, invitee, role), token);
        }

        public async Task RespondToGroupInvitationAsync(Guid id, bool accept, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!_groupInvitations.TryGetValue(id, out var invitation))
            {
                throw new GroupException("GroupInvitationNotPending");
            }

            if (accept && invitation.Fee != 0)
            {
                throw new GroupException("PaidGroupInvitationNotSupported");
            }

            if (!_groupInvitations.TryRemove(new KeyValuePair<Guid, GroupInvitationEvent>(id, invitation)))
            {
                throw new GroupException("GroupInvitationNotPending");
            }

            var dialog = accept ? InstantDialog.GroupInvitationAccept : InstantDialog.GroupInvitationDecline;
            await QueueGroupInstantAsync(invitation.GroupId, id, dialog, "name", "message", token).ConfigureAwait(false);
        }

        public async Task StartGroupChatAsync(Guid group, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.Token, token);
            if (IsGroupChatOpen(group))
            {
                return;
            }

            await _queueReady.Task.WaitAsync(TimeSpan.FromSeconds(35), stop.Token).ConfigureAwait(false);
            if (!_eventQueueReady)
            {
                throw new GroupException("GroupEventQueueUnavailable");
            }

            var reply = new TaskCompletionSource<Guid>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_groupStarts.TryAdd(group, reply))
            {
                throw new GroupException("GroupChatStartInProgress");
            }

            try
            {
                await QueueGroupInstantAsync(group, group, InstantDialog.GroupChatStart, _accountName, string.Empty, stop.Token).ConfigureAwait(false);
                await reply.Task.WaitAsync(TimeSpan.FromSeconds(20), stop.Token).ConfigureAwait(false);
            }
            finally
            {
                _groupStarts.TryRemove(group, out _);
            }
        }

        public async Task<IReadOnlyList<GroupMember>> GetGroupMembersAsync(Guid group, CancellationToken token)
        {
            const int pageSize = 100;
            var members = new Dictionary<Guid, GroupMember>();
            for (var offset = 0; offset < 10000; offset += pageSize)
            {
                var page = await ReadGroupMembersPageAsync(group, offset, pageSize, token).ConfigureAwait(false);
                foreach (var member in page)
                {
                    if (!members.TryAdd(member.AgentId, member))
                    {
                        throw new GroupException("GroupRosterPaginationRepeatedMember");
                    }
                }

                if (page.Count < pageSize)
                {
                    return Array.AsReadOnly(members.Values.ToArray());
                }
            }

            throw new GroupException("GroupRosterPaginationLimit");
        }

        private async Task<IReadOnlyList<GroupMember>> ReadGroupMembersPageAsync(Guid group, int offset, int pageSize, CancellationToken token)
        {
            var fields = new Dictionary<string, LlsdXml.Value>
            {
                ["group_id"] = new LlsdXml.Scalar<Guid>(group),
                ["page_size"] = new LlsdXml.Scalar<int>(pageSize),
            };
            if (offset > 0)
            {
                fields["page_start"] = new LlsdXml.Scalar<int>(offset);
            }

            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(fields)));
            var reply = await SendCapabilityAsync("GroupMemberData", HttpMethod.Post, token, body, LlsdXml.MediaType, null).ConfigureAwait(false);
            if (reply.ReadLlsdXml() is not LlsdXml.Map response || ConversationId(response, "group_id") != group || response.Entries.GetValueOrDefault("members") is not LlsdXml.Map members)
            {
                throw new GroupException("InvalidGroupRoster");
            }

            var titles = response.Entries.GetValueOrDefault("titles") as LlsdXml.Array;
            var result = new List<GroupMember>(members.Entries.Count);
            foreach (var entry in members.Entries)
            {
                if (!Guid.TryParse(entry.Key, out var id) || id == Guid.Empty || entry.Value is not LlsdXml.Map member)
                {
                    throw new GroupException("InvalidGroupRosterMember");
                }

                var index = (member.Entries.GetValueOrDefault("title") as LlsdXml.Scalar<int>)?.Data ?? 0;
                var title = string.Empty;
                if (titles is not null && index >= 0 && index < titles.Items.Count && titles.Items[index] is LlsdXml.Scalar<string> value)
                {
                    title = value.Data;
                }

                result.Add(new GroupMember(id, member.Entries.ContainsKey("owner"), title));
            }

            return result.AsReadOnly();
        }

        public async Task<IReadOnlyList<SimGroupRole>> GetGroupRolesAsync(Guid group, CancellationToken token)
        {
            var read = await ReadGroupAsync(MessageId.GroupRoleDataRequest, group, token).ConfigureAwait(false);
            return read.Roles;
        }

        public async Task<IReadOnlyList<SimGroupTitle>> GetGroupTitlesAsync(Guid group, CancellationToken token)
        {
            var read = await ReadGroupAsync(MessageId.GroupTitlesRequest, group, token).ConfigureAwait(false);
            return read.Titles;
        }

        private async Task<GroupRead> ReadGroupAsync(MessageId kind, Guid group, CancellationToken token)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(GetRegionContext().Token, token);
            var request = Guid.NewGuid();
            var read = new GroupRead(group, kind);
            _groupReads[request] = read;
            try
            {
                await QueueGroupCommandAsync(kind, group, request, stop.Token).ConfigureAwait(false);
                await read.Completion.Task.WaitAsync(TimeSpan.FromSeconds(15), stop.Token).ConfigureAwait(false);
                return read;
            }
            finally
            {
                _groupReads.TryRemove(request, out _);
            }
        }

        public Task QueueGroupCommandAsync(MessageId kind, Guid group, Guid request, CancellationToken token)
        {
            var login = _login!;
            var body = kind == MessageId.AgentDataUpdateRequest
                ? SimMessages.Logout(login.Agent, login.Session)
                : SimMessages.GroupRequest(login.Agent, login.Session, group, request == Guid.Empty ? null : request);
            return QueueGroupPacketAsync(kind, body, token);
        }

        private Task QueueGroupInstantAsync(Guid group, Guid id, InstantDialog dialog, string name, string text, CancellationToken token)
        {
            var login = _login!;
            var message = new SimInstantMessage(login.Agent, group, id, dialog, name, text, false);
            return QueueGroupPacketAsync(MessageId.ImprovedInstantMessage, SimMessages.InstantMessage(login.Agent, login.Session, message), token);
        }

        private Task QueueGroupPacketAsync(MessageId kind, byte[] body, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (Interlocked.Increment(ref _queuedChat) > ChatLimit)
            {
                Interlocked.Decrement(ref _queuedChat);
                throw new GroupException("GroupCommandQueueFull");
            }

            var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_inbox.Writer.TryWrite(new GroupCommand(kind, body, token, sent)))
            {
                Interlocked.Decrement(ref _queuedChat);
                throw new GroupException("GroupSessionClosed");
            }

            return sent.Task.WaitAsync(token);
        }

        private void HandleGroupCommand(GroupCommand command)
        {
            Interlocked.Decrement(ref _queuedChat);
            if (command.Token.IsCancellationRequested)
            {
                command.Sent.TrySetCanceled(command.Token);
                return;
            }

            if (_closing || !_ready || _chatInFlight.Count >= ChatLimit)
            {
                command.Sent.TrySetException(new GroupException("GroupCommandUnavailable"));
                return;
            }

            var zeroCode = command.Kind is MessageId.ImprovedInstantMessage or MessageId.ActivateGroup or MessageId.UpdateGroupInfo;
            _chatInFlight.Add(_circuit.Send(command.Kind, command.Body, true, zeroCode, Now));
            command.Sent.TrySetResult();
        }

        private void HandleGroupPacket(Packet packet, Guid agent)
        {
            if (packet.Message == MessageId.LeaveGroupReply)
            {
                if (SimMessages.TryReadLeaveGroupReply(packet.Body, agent, out var group, out var success))
                {
                    if (success)
                    {
                        _groupChats.TryRemove(group, out _);
                        _groupMemberships.TryRemove(group, out _);
                        if (_activeGroup?.GroupId == group)
                        {
                            _activeGroup = null;
                            _events.TryWrite(new ActiveGroupEvent(Guid.Empty));
                        }

                        _events.TryWrite(new GroupMembershipEndedEvent(group));
                        if (_login is { } login && _ready == true && _closing == false)
                        {
                            // The viewer refreshes all group/agent data after leaving a group.
                            _circuit.Send(MessageId.AgentDataUpdateRequest, SimMessages.Logout(login.Agent, login.Session), true, false, Now);
                        }
                    }

                    if (_groupLeaves.TryGetValue(group, out var leave))
                    {
                        leave.TrySetResult(success);
                    }
                }

                return;
            }

            if (packet.Message == MessageId.AgentDataUpdate)
            {
                if (SimMessages.TryReadActiveGroupDetails(packet.Body, agent, out var group))
                {
                    var update = new ActiveGroupEvent(group.GroupId)
                    {
                        GroupTitle = group.GroupTitle,
                        GroupPowers = group.GroupPowers,
                        GroupName = group.GroupName,
                    };
                    _activeGroup = group.GroupId == Guid.Empty ? null : update;
                    _events.TryWrite(update);
                }

                return;
            }

            if (packet.Body.Length < 48 || !_groupReads.TryGetValue(new Guid(packet.Body.AsSpan(32, 16), bigEndian: true), out var read))
            {
                return;
            }

            var request = new Guid(packet.Body.AsSpan(32, 16), bigEndian: true);
            if (packet.Message == MessageId.GroupTitlesReply && read.Kind == MessageId.GroupTitlesRequest && SimMessages.TryReadGroupTitles(packet.Body, agent, read.Group, request, out var titles))
            {
                read.Titles = Array.AsReadOnly(titles);
                read.Completion.TrySetResult();
            }
            else if (packet.Message == MessageId.GroupRoleDataReply
                && read.Kind == MessageId.GroupRoleDataRequest
                && SimMessages.TryReadGroupRoles(packet.Body, agent, read.Group, request, out var total, out var roles))
            {
                foreach (var role in roles)
                {
                    read.RoleRows[role.Id] = role;
                }

                if (read.RoleRows.Count == total)
                {
                    read.Roles = Array.AsReadOnly(read.RoleRows.Values.ToArray());
                    read.Completion.TrySetResult();
                }
            }
        }

        private void PublishGroupInvitation(SimInstantMessage message, ReadOnlySpan<byte> bucket, Guid ownAgent)
        {
            if (!message.FromGroup
                || message.Recipient != ownAgent
                || message.Sender == Guid.Empty
                || message.Conversation == Guid.Empty
                || !SimMessages.TryReadGroupInvitation(bucket, out var fee, out var role))
            {
                return;
            }

            var invite = new GroupInvitationEvent(message.Sender, message.Conversation, role, message.SenderName, message.Text, fee);
            if (_groupInvitations.Count < 128 && _groupInvitations.TryAdd(invite.InvitationId, invite))
            {
                _events.TryWrite(invite);
            }
        }

        private void PublishGroupMembership(LlsdXml.Map body)
        {
            if (body.Entries.GetValueOrDefault("body") is LlsdXml.Map nested)
            {
                body = nested;
            }

            if (body.Entries.GetValueOrDefault("AgentData") is not LlsdXml.Array agents
                || agents.Items.FirstOrDefault() is not LlsdXml.Map agent
                || ConversationId(agent, "AgentID") != AgentId
                || body.Entries.GetValueOrDefault("GroupData") is not LlsdXml.Array groups)
            {
                return;
            }

            var newGroups = body.Entries.GetValueOrDefault("NewGroupData") as LlsdXml.Array;
            for (var index = 0; index < groups.Items.Count; index++)
            {
                if (groups.Items[index] is not LlsdXml.Map row)
                {
                    continue;
                }

                var group = ConversationId(row, "GroupID");
                if (group == Guid.Empty)
                {
                    continue;
                }

                bool? listInProfile = newGroups is not null && index < newGroups.Items.Count
                    && newGroups.Items[index] is LlsdXml.Map newGroup
                    ? ConversationBool(newGroup, "ListInProfile")
                    : null;
                var membership = new GroupMembershipEvent(group, ConversationText(row, "GroupName") ?? string.Empty)
                {
                    InsigniaId = ConversationId(row, "GroupInsigniaID"),
                    GroupPowers = ConversationUInt64(row, "GroupPowers"),
                    AcceptNotices = ConversationBool(row, "AcceptNotices") == true,
                    Contribution = ConversationInt(row, "Contribution"),
                    ListInProfile = listInProfile,
                };
                _groupMemberships[group] = membership;
                _events.TryWrite(membership);
            }
        }

        private bool CompleteGroupStart(Guid temporary, Guid session, bool success)
        {
            if (!_groupStarts.TryGetValue(temporary, out var pending))
            {
                return false;
            }

            if (success && session != Guid.Empty)
            {
                _groupChats[temporary] = session;
                pending.TrySetResult(session);
            }
            else
            {
                pending.TrySetException(new GroupException("GroupChatStartRejected"));
            }

            return true;
        }

        private void PublishGroupMembershipEnded(LlsdXml.Map body)
        {
            if (body.Entries.GetValueOrDefault("body") is LlsdXml.Map nested)
            {
                body = nested;
            }

            if (body.Entries.GetValueOrDefault("AgentData") is not LlsdXml.Array { Items.Count: 1 } agents
                || agents.Items[0] is not LlsdXml.Map agent
                || ConversationId(agent, "AgentID") != AgentId)
            {
                return;
            }

            var group = ConversationId(agent, "GroupID");
            if (group == Guid.Empty)
            {
                return;
            }

            if (_groupMemberships.TryRemove(group, out _) == false)
            {
                // The viewer ignores a drop for a group that is not in its membership list.
                return;
            }

            if (_groupStarts.TryRemove(group, out var start))
            {
                start.TrySetException(new GroupException("GroupMembershipEnded"));
            }

            _groupChats.TryRemove(group, out _);
            if (_activeGroup?.GroupId == group)
            {
                _activeGroup = null;
                _events.TryWrite(new ActiveGroupEvent(Guid.Empty));
            }

            _events.TryWrite(new GroupMembershipEndedEvent(group));
            if (_login is { } login && _ready == true && _closing == false)
            {
                // The viewer refreshes all group/agent data after an AgentDropGroup event.
                _circuit.Send(MessageId.AgentDataUpdateRequest, SimMessages.Logout(login.Agent, login.Session), true, false, Now);
            }
        }

        private sealed record GroupCommand(MessageId Kind, byte[] Body, CancellationToken Token, TaskCompletionSource Sent) : Input;

        private sealed class GroupRead(Guid group, MessageId kind)
        {
            public Guid Group { get; } = group;
            public MessageId Kind { get; } = kind;
            public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public Dictionary<Guid, SimGroupRole> RoleRows { get; } = [];
            public IReadOnlyList<SimGroupRole> Roles { get; set; } = [];
            public IReadOnlyList<SimGroupTitle> Titles { get; set; } = [];
        }
    }
}
