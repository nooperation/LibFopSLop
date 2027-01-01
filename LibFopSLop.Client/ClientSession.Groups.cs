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
        private readonly ConcurrentDictionary<Guid, byte> _groupEjectionChecks = new();
        private readonly ConcurrentDictionary<Guid, GroupRead> _groupReads = new();
        private readonly ConcurrentDictionary<Guid, GroupMemberRead> _groupMemberReads = new();
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource<bool>> _groupLeaves = new();
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource<SimJoinGroupReply>> _groupJoins = new();
        private TaskCompletionSource<SimCreateGroupReply>? _groupCreate;
        private readonly ConcurrentDictionary<Guid, GroupMembershipEvent> _groupMemberships = new();
        private readonly ConcurrentDictionary<Guid, HashSet<Guid>> _knownGroupMembers = new();
        private volatile ActiveGroupEvent? _activeGroup;

        internal ActiveGroupEvent? ActiveGroup => _activeGroup;

        /// <summary>
        /// Members seen in any successful roster fetch, mirroring LLGroupMgr::mMembers so the role-member completion
        /// can give each known member the Everyone role (llgroupmgr.cpp:1327-1345).
        /// </summary>
        internal IReadOnlyCollection<Guid> GetKnownGroupMemberIds(Guid group)
        {
            if (_knownGroupMembers.TryGetValue(group, out var members) == false)
            {
                return Array.Empty<Guid>();
            }

            lock (members)
            {
                return members.ToArray();
            }
        }

        private void RememberGroupMembers(Guid group, IEnumerable<Guid> members)
        {
            var known = _knownGroupMembers.GetOrAdd(group, _ => []);
            lock (known)
            {
                foreach (var member in members)
                {
                    if (member != Guid.Empty)
                    {
                        known.Add(member);
                    }
                }
            }
        }
        internal IReadOnlyList<GroupMembershipEvent> GroupMemberships => _groupMemberships.Values.ToArray();

        public bool IsGroupChatOpen(Guid group)
        {
            return _groupChats.ContainsKey(group);
        }

        /// <summary>The active chat session id for a group, or Guid.Empty when its group chat is not open.</summary>
        public Guid GetGroupChatSessionId(Guid group)
        {
            return _groupChats.GetValueOrDefault(group);
        }

        /// <summary>Sends a group-chat session leave and removes the local session state.</summary>
        public async Task LeaveGroupChatAsync(Guid group, CancellationToken token)
        {
            var session = GetGroupChatSessionId(group);
            if (session == Guid.Empty)
            {
                return;
            }

            try
            {
                await QueueGroupInstantAsync(
                    session,
                    session,
                    InstantDialog.SessionLeave,
                    _accountName,
                    string.Empty,
                    token).ConfigureAwait(false);
            }
            finally
            {
                _groupChats.TryRemove(group, out _);
                ClearChatSessionParticipants(session);
            }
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

        public async Task<GroupCreationResult> CreateGroupAsync(
            string name,
            string charter,
            bool showInList,
            Guid insignia,
            int membershipFee,
            bool openEnrollment,
            bool allowPublish,
            bool maturePublish,
            CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(name);
            ArgumentNullException.ThrowIfNull(charter);
            name = name.Trim();
            if (name.Length is < 4 or > 35 || name.Any(character => character is < (char)0x20 or > (char)0x7e))
            {
                throw new ArgumentException("Group names are 4-35 printable ASCII characters; use the trimmed viewer name.", nameof(name));
            }
            if (charter.Contains((char)0) == true || System.Text.Encoding.UTF8.GetByteCount(charter) > ushort.MaxValue - 1)
            {
                throw new ArgumentException("The group charter must contain no NUL and fit its variable-2 field.", nameof(charter));
            }
            ArgumentOutOfRangeException.ThrowIfNegative(membershipFee);

            var pending = new TaskCompletionSource<SimCreateGroupReply>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (Interlocked.CompareExchange(ref _groupCreate, pending, null) is not null)
            {
                throw new GroupException("GroupCreationInProgress");
            }

            try
            {
                var login = _login!;
                await QueueGroupPacketAsync(
                    MessageId.CreateGroupRequest,
                    SimMessages.CreateGroupRequest(
                        login.Agent,
                        login.Session,
                        name,
                        charter,
                        showInList,
                        insignia,
                        membershipFee,
                        openEnrollment,
                        allowPublish,
                        maturePublish),
                    token).ConfigureAwait(false);
                var reply = await AwaitGroupCreateReplyAsync(pending, token).ConfigureAwait(false);
                if (reply.Success == true)
                {
                    // LLGroupMgr::processCreateGroupReply fakes a full-power membership named "new group" until
                    // AgentGroupDataUpdate replaces it.
                    _groupMemberships.TryAdd(reply.GroupId, new GroupMembershipEvent(reply.GroupId, "new group")
                    {
                        GroupPowers = ulong.MaxValue,
                        AcceptNotices = true,
                        Contribution = 0,
                        ListInProfile = true,
                    });
                    await QueueGroupCommandAsync(MessageId.AgentDataUpdateRequest, default, default, token).ConfigureAwait(false);
                }

                return new GroupCreationResult(reply.GroupId, reply.Success, reply.Message);
            }
            finally
            {
                Interlocked.CompareExchange(ref _groupCreate, null, pending);
            }
        }

        public async Task<GroupJoinResult> JoinGroupAsync(Guid group, int membershipFee, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(group, Guid.Empty);
            ArgumentOutOfRangeException.ThrowIfNegative(membershipFee);
            if (_login?.Benefits?.GroupMembershipLimit is { } limit && _groupMemberships.Count >= limit)
            {
                throw new GroupException("GroupMembershipLimitReached");
            }
            if (membershipFee > 0 && GetObservedMoneyBalance() is { } balance && balance.Amount < membershipFee)
            {
                throw new GroupException("GroupJoinInsufficientFunds");
            }

            var pending = new TaskCompletionSource<SimJoinGroupReply>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_groupJoins.Count >= 64 || _groupJoins.TryAdd(group, pending) == false)
            {
                throw new GroupException("GroupJoinInProgress");
            }

            try
            {
                await QueueGroupCommandAsync(MessageId.JoinGroupRequest, group, default, token).ConfigureAwait(false);
                var reply = await AwaitGroupJoinReplyAsync(pending, token).ConfigureAwait(false);
                return new GroupJoinResult(reply.GroupId, reply.Success);
            }
            finally
            {
                _groupJoins.TryRemove(group, out _);
            }
        }

        private async Task<SimCreateGroupReply> AwaitGroupCreateReplyAsync(TaskCompletionSource<SimCreateGroupReply> pending, CancellationToken token)
        {
            var context = GetRegionContext();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(linked.Token, deadline.Token);
            try
            {
                return await pending.Task.WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && linked.IsCancellationRequested == false)
            {
                throw new GroupException("GroupCreationTimeout");
            }
        }

        private async Task<SimJoinGroupReply> AwaitGroupJoinReplyAsync(TaskCompletionSource<SimJoinGroupReply> pending, CancellationToken token)
        {
            var context = GetRegionContext();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(linked.Token, deadline.Token);
            try
            {
                return await pending.Task.WaitAsync(stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && linked.IsCancellationRequested == false)
            {
                throw new GroupException("GroupJoinTimeout");
            }
        }

        public async Task<IReadOnlyList<Guid>> GetGroupBansAsync(Guid group, CancellationToken token)
        {
            var bans = await GetGroupBanListAsync(group, token).ConfigureAwait(false);
            return Array.AsReadOnly(bans.Select(ban => ban.AgentId).ToArray());
        }

        public async Task<IReadOnlyList<GroupBan>> GetGroupBanListAsync(Guid group, CancellationToken token)
        {
            var reply = await SendCapabilityAsync("GroupAPIv1", HttpMethod.Get, token, null, null, $"?group_id={group:D}").ConfigureAwait(false);
            if (reply.ReadLlsdXml() is not LlsdXml.Map data || ConversationId(data, "group_id") != group)
            {
                throw new GroupException("InvalidGroupBanList");
            }

            return ReadGroupBanList(data, group);
        }

        public Task SetGroupBanAsync(Guid group, Guid agent, bool banned, CancellationToken token)
        {
            return SetGroupBanAndReadAsync(group, agent, banned, false, token);
        }

        /// <summary>
        /// Applies a ban change and returns the ban entries echoed by the service. When <paramref name="refresh"/> is true
        /// the method performs the viewer's BAN_UPDATE follow-up GET and returns the refreshed list.
        /// </summary>
        public async Task<IReadOnlyList<GroupBan>> SetGroupBanAndReadAsync(Guid group, Guid agent, bool banned, bool refresh, CancellationToken token)
        {
            var fields = new Dictionary<string, LlsdXml.Value>
            {
                ["ban_action"] = new LlsdXml.Scalar<int>(banned ? 1 : 2),
                ["ban_ids"] = new LlsdXml.Array([new LlsdXml.Scalar<Guid>(agent)]),
            };
            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(fields)));
            var reply = await SendCapabilityAsync("GroupAPIv1", HttpMethod.Post, token, body, LlsdXml.MediaType, $"?group_id={group:D}")
                .ConfigureAwait(false);
            if (refresh == true)
            {
                return await GetGroupBanListAsync(group, token).ConfigureAwait(false);
            }

            // The status alone tells that the change was taken: the grid answers 201 without LLSD (llgroupmgr.cpp:2109-2120)
            LlsdXml.Map? data;
            try
            {
                data = reply.ReadLlsdXml() as LlsdXml.Map;
            }
            catch (GridException)
            {
                data = null;
            }

            return data?.Entries.ContainsKey("ban_list") == true ? ReadGroupBanList(data, group) : [];
        }

        private static IReadOnlyList<GroupBan> ReadGroupBanList(LlsdXml.Map data, Guid group)
        {
            if (ConversationId(data, "group_id") != group || data.Entries.GetValueOrDefault("ban_list") is not LlsdXml.Map entries)
            {
                throw new GroupException("InvalidGroupBanList");
            }

            var bans = new List<GroupBan>(entries.Entries.Count);
            foreach (var entry in entries.Entries)
            {
                if (!Guid.TryParse(entry.Key, out var id) || id == Guid.Empty || entry.Value is not LlsdXml.Map details)
                {
                    throw new GroupException("InvalidGroupBanEntry");
                }

                var date = details.Entries.GetValueOrDefault("ban_date") switch
                {
                    LlsdXml.Scalar<DateTimeOffset> value => value.Data,
                    LlsdXml.Scalar<string> text when DateTimeOffset.TryParse(text.Data, out var parsed) => parsed,
                    _ => (DateTimeOffset?)null,
                };
                bans.Add(new GroupBan(id, date));
            }

            return bans.AsReadOnly();
        }

        public Task SendGroupNoticeAsync(Guid group, string text, CancellationToken token)
        {
            return QueueGroupInstantAsync(group, Guid.Empty, InstantDialog.GroupNotice, _accountName, text, token);
        }

        /// <summary>
        /// Sends a group notice carrying an owned inventory item. The viewer packs the item's id and owner as LLSD XML
        /// in the binary bucket so recipients can fetch it as a group-notice offer.
        /// </summary>
        public async Task SendGroupNoticeAsync(Guid group, string text, Guid attachmentItemId, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(attachmentItemId, Guid.Empty);
            var details = await FetchInventoryItemDetailsAsync(attachmentItemId, InventorySource.Personal, token).ConfigureAwait(false);
            if (details.Item.Id != attachmentItemId || details.OwnerId is not { } ownerId || ownerId != AgentId)
            {
                throw new InvalidOperationException("Only an owned personal inventory item can be attached to a group notice.");
            }

            var item = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>(StringComparer.Ordinal)
            {
                ["item_id"] = new LlsdXml.Scalar<Guid>(attachmentItemId),
                ["owner_id"] = new LlsdXml.Scalar<Guid>(ownerId),
            });
            var xml = System.Text.Encoding.UTF8.GetBytes(LlsdXml.Write(item));
            var bucket = new byte[xml.Length + 1];
            xml.CopyTo(bucket, 0);
            await QueueGroupInstantAsync(group, Guid.Empty, InstantDialog.GroupNotice, _accountName, text, bucket, token).ConfigureAwait(false);
        }

        private void PublishGroupNotice(SimInstantMessage message, ReadOnlySpan<byte> bucket, Guid auxId)
        {
            Guid group;
            bool attachment;
            byte assetType = 0;
            var itemName = string.Empty;
            if (auxId != Guid.Empty)
            {
                // Aux id form, offline capability rows only: asset_id is the group id and the bucket is
                // "asset_type|wearable_type|item_name" text (llimprocessing.cpp:685-705). Live UDP notices always use the
                // binary header below; their session id is the attachment's transaction id, not the group.
                group = auxId;
                attachment = bucket.Length > 1;
                if (attachment == true)
                {
                    var text = System.Text.Encoding.UTF8.GetString(bucket).TrimEnd('\0');
                    var parts = text.Split('|');
                    if (parts.Length > 0 && int.TryParse(parts[0], System.Globalization.NumberStyles.Integer,
                            System.Globalization.CultureInfo.InvariantCulture, out var parsed) == true && parsed is >= 0 and <= byte.MaxValue)
                    {
                        assetType = (byte)parsed;
                    }

                    itemName = parts.Length > 2 ? parts[2] : string.Empty;
                }
            }
            else if (SimMessages.TryReadGroupNotice(bucket, out group, out attachment) == true)
            {
                assetType = bucket[1];
                itemName = System.Text.Encoding.UTF8.GetString(bucket[18..^1]);
            }
            else
            {
                return;
            }

            // The viewer drops notices from muted groups and from muted resident senders before publishing.
            if (IsMuted(group, null, ObjectMuteFlags.DontMuteTextChat) == true
                || (message.Sender != Guid.Empty && IsMuted(message.Sender, message.SenderName, ObjectMuteFlags.DontMuteTextChat) == true))
            {
                return;
            }

            var separator = message.Text.IndexOf('|');
            var subject = separator >= 0 ? message.Text[..separator] : message.Text;
            var body = separator >= 0 ? message.Text[(separator + 1)..] : string.Empty;
            InventoryOfferEvent? attachmentOffer = null;
            if (attachment == true)
            {
                // Group notice attachments stay pending until the reader chooses to receive them.
                // The old generic inventory-offer notification made merely opening a notice accept it.
                attachmentOffer = PublishInventoryOffer(
                    message with { Dialog = InstantDialog.GroupNotice },
                    assetType,
                    null,
                    itemName,
                    publishEvent: false);
            }

            var notice = new GroupNoticeEvent(group, message.SenderName, subject, body, attachment)
            {
                AttachmentTransactionId = attachmentOffer?.TransactionId ?? Guid.Empty,
                AttachmentAssetType = assetType,
                AttachmentName = itemName,
            };
            _events.TryWrite(message.Dialog == InstantDialog.GroupNoticeRequested ? new RequestedGroupNoticeEvent(notice) : notice);
        }

        public Task InviteToGroupAsync(Guid group, Guid invitee, Guid role, CancellationToken token)
        {
            var login = _login!;
            return QueueGroupPacketAsync(MessageId.InviteGroupRequest, SimMessages.InviteGroup(login.Agent, login.Session, group, invitee, role), token);
        }

        public Task RespondToGroupInvitationAsync(GroupInvitationEvent invitation, bool accept, int agreedFee, CancellationToken token)
        {
            var id = invitation.PendingId != Guid.Empty ? invitation.PendingId
                : invitation.InvitationId != Guid.Empty ? invitation.InvitationId : invitation.GroupId;
            _groupInvitations.TryAdd(id, invitation);
            return RespondToGroupInvitationAsync(id, accept, agreedFee, token);
        }

        public async Task RespondToGroupInvitationAsync(Guid id, bool accept, int agreedFee, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!_groupInvitations.TryGetValue(id, out var invitation))
            {
                throw new GroupException("GroupInvitationNotPending");
            }

            if (accept && invitation.Fee > 0)
            {
                if (agreedFee != invitation.Fee)
                {
                    throw new GroupException("GroupInvitationFeeNotAgreed");
                }

                if (GetObservedMoneyBalance() is { } balance && balance.Amount < invitation.Fee)
                {
                    throw new GroupException("GroupJoinInsufficientFunds");
                }
            }

            if (!_groupInvitations.TryRemove(new KeyValuePair<Guid, GroupInvitationEvent>(id, invitation)))
            {
                throw new GroupException("GroupInvitationNotPending");
            }

            if (invitation.IsOffline == true && invitation.InvitationId == Guid.Empty)
            {
                // The viewer answers an offline invite through the capability and then refreshes agent group data
                // (llviewermessage.cpp:606-630, send_join_group_response).
                await RespondToOfflineGroupInviteAsync(invitation.GroupId, accept, token).ConfigureAwait(false);
                await QueueGroupCommandAsync(MessageId.AgentDataUpdateRequest, default, default, token).ConfigureAwait(false);
                return;
            }

            var dialog = accept ? InstantDialog.GroupInvitationAccept : InstantDialog.GroupInvitationDecline;
            await QueueGroupInstantAsync(invitation.GroupId, invitation.InvitationId, dialog, "name", "message", token).ConfigureAwait(false);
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

        public Task<IReadOnlyList<GroupMember>> GetGroupMembersAsync(Guid group, CancellationToken token)
        {
            return GetGroupMembersAsync(group, null, false, token);
        }

        public async Task<IReadOnlyList<GroupMember>> GetGroupMembersAsync(Guid group, string? sortColumn, bool sortDescending, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(group, Guid.Empty);
            var column = GroupMemberSortColumn(sortColumn);
            if (GetRegionContext().Grants.Contains("GroupMemberData") == false)
            {
                var legacy = await GetGroupMembersLegacyAsync(group, token).ConfigureAwait(false);
                return Array.AsReadOnly(legacy.Where(member => member.AgentId != Guid.Empty)
                    .Select(member => new GroupMember(member.AgentId, member.IsOwner, member.Title)
                    {
                        Contribution = member.Contribution,
                        Powers = member.Powers,
                        OnlineStatus = member.OnlineStatus,
                    }).ToArray());
            }

            const int pageSize = 100;
            var members = new Dictionary<Guid, GroupMember>();
            for (var offset = 0; offset < 10000; offset += pageSize)
            {
                var page = await ReadGroupMembersPageAsync(group, offset, pageSize, column, sortDescending, token).ConfigureAwait(false);
                RememberGroupMembers(group, page.Select(member => member.AgentId));
                var known = members.Count;
                foreach (var member in page)
                {
                    members[member.AgentId] = member; // Comes again when somebody joined or left between two pages
                }

                // Done with a page that is short or brings nobody new (llgroupmgr.cpp:2451)
                if (page.Count < pageSize || members.Count == known)
                {
                    return Array.AsReadOnly(members.Values.ToArray());
                }
            }

            throw new GroupException("GroupRosterPaginationLimit");
        }

        public async Task<IReadOnlyList<SimGroupMember>> GetGroupMembersLegacyAsync(Guid group, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(group, Guid.Empty);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(GetRegionContext().Token, token);
            var login = _login!;
            var request = Guid.NewGuid();
            var read = new GroupMemberRead(group);
            if (_groupMemberReads.TryAdd(request, read) == false)
            {
                throw new GroupException("GroupMemberRequestInProgress");
            }

            try
            {
                await QueueGroupPacketAsync(MessageId.GroupMembersRequest, SimMessages.GroupMembersRequest(login.Agent, login.Session, group, request), stop.Token)
                    .ConfigureAwait(false);
                var members = await read.Reply.Task.WaitAsync(TimeSpan.FromSeconds(15), stop.Token).ConfigureAwait(false);
                RememberGroupMembers(group, members.Select(member => member.AgentId));
                return members;
            }
            finally
            {
                _groupMemberReads.TryRemove(request, out _);
            }
        }

        private async Task<IReadOnlyList<GroupMember>> ReadGroupMembersPageAsync(Guid group, int offset, int pageSize, uint sortColumn, bool sortDescending, CancellationToken token)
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

            if (sortColumn != 0)
            {
                fields["sort_column"] = new LlsdXml.Scalar<int>(checked((int)sortColumn));
                if (sortDescending == true)
                {
                    fields["sort_descending"] = new LlsdXml.Scalar<int>(1);
                }
            }

            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(fields)));
            var reply = await SendCapabilityAsync("GroupMemberData", HttpMethod.Post, token, body, LlsdXml.MediaType, null).ConfigureAwait(false);
            if (reply.ReadLlsdXml() is not LlsdXml.Map response || ConversationId(response, "group_id") != group || response.Entries.GetValueOrDefault("members") is not LlsdXml.Map members)
            {
                throw new GroupException("InvalidGroupRoster");
            }

            var titles = response.Entries.GetValueOrDefault("titles") as LlsdXml.Array;
            var defaultTitle = titles is { Items.Count: > 0 } && titles.Items[0] is LlsdXml.Scalar<string> titleText
                ? titleText.Data
                : string.Empty;
            var defaults = response.Entries.GetValueOrDefault("defaults") as LlsdXml.Map;
            var defaultPowers = GroupMemberPowers(defaults?.Entries.GetValueOrDefault("default_powers"), 0);
            var result = new List<GroupMember>(members.Entries.Count);
            foreach (var entry in members.Entries)
            {
                if (!Guid.TryParse(entry.Key, out var id) || id == Guid.Empty || entry.Value is not LlsdXml.Map member)
                {
                    throw new GroupException("InvalidGroupRosterMember");
                }

                var title = defaultTitle;
                if (member.Entries.TryGetValue("title", out var titleValue) == true)
                {
                    if (titleValue is not LlsdXml.Scalar<int> index || titles is null || index.Data < 0
                        || index.Data >= titles.Items.Count || titles.Items[index.Data] is not LlsdXml.Scalar<string> selected)
                    {
                        throw new GroupException("InvalidGroupRosterTitle");
                    }

                    title = selected.Data;
                }

                var contribution = member.Entries.GetValueOrDefault("donated_square_meters") is LlsdXml.Scalar<int> donation
                    ? donation.Data
                    : 0;
                var powers = GroupMemberPowers(member.Entries.GetValueOrDefault("powers"), defaultPowers);
                var online = member.Entries.GetValueOrDefault("last_login") switch
                {
                    LlsdXml.Scalar<string> lastLogin => lastLogin.Data,
                    LlsdXml.Scalar<DateTimeOffset> lastLogin => lastLogin.Data.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                    _ => "unknown",
                };
                result.Add(new GroupMember(id, member.Entries.ContainsKey("owner"), title)
                {
                    Contribution = contribution,
                    Powers = powers,
                    OnlineStatus = online,
                });
            }

            return result.AsReadOnly();
        }

        private static uint GroupMemberSortColumn(string? name)
        {
            return name switch
            {
                null or "" => 0,
                "name" => 1,
                "donated" => 2,
                "online" => 3,
                "title" => 4,
                _ => 0,
            };
        }

        private static ulong GroupMemberPowers(LlsdXml.Value? value, ulong fallback)
        {
            switch (value)
            {
                case LlsdXml.Scalar<string> text:
                    var digits = text.Data.Trim();
                    if (digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase) == true)
                    {
                        digits = digits[2..];
                    }

                    return ulong.TryParse(digits, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
                case LlsdXml.Scalar<int> signed when signed.Data >= 0:
                    return (ulong)signed.Data;
                case LlsdXml.Scalar<uint> unsigned:
                    return unsigned.Data;
                default:
                    return fallback;
            }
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
            return QueueGroupInstantAsync(group, id, dialog, name, text, [0], token);
        }

        private Task QueueGroupInstantAsync(Guid group, Guid id, InstantDialog dialog, string name, string text, byte[] bucket, CancellationToken token)
        {
            var login = _login!;
            var message = new SimInstantMessage(login.Agent, group, id, dialog, name, text, false);
            return QueueGroupPacketAsync(MessageId.ImprovedInstantMessage, SimMessages.InstantMessage(login.Agent, login.Session, message, bucket), token);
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
            if (!WriteInbox(new GroupCommand(kind, body, token, sent)))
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
            if (packet.Message == MessageId.CreateGroupReply)
            {
                if (SimMessages.TryReadCreateGroupReply(packet.Body, out var created) && created.AgentId == agent)
                {
                    Interlocked.Exchange(ref _groupCreate, null)?.TrySetResult(created);
                }

                return;
            }

            if (packet.Message == MessageId.JoinGroupReply)
            {
                if (SimMessages.TryReadJoinGroupReply(packet.Body, out var joined) && joined.AgentId == agent)
                {
                    if (_groupJoins.TryGetValue(joined.GroupId, out var pendingJoin))
                    {
                        pendingJoin.TrySetResult(joined);
                    }

                    // LLGroupMgr::processJoinGroupReply refreshes all group data on any successful reply, including
                    // one with no pending JoinGroupAsync.
                    if (joined.Success == true && _login is { } login)
                    {
                        _circuit.Send(MessageId.AgentDataUpdateRequest, SimMessages.Logout(login.Agent, login.Session), true, false, Now);
                    }
                }

                return;
            }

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

            if (packet.Message == MessageId.GroupMembersReply && packet.Body.Length >= 49)
            {
                var memberRequest = new Guid(packet.Body.AsSpan(32, 16), bigEndian: true);
                if (_groupMemberReads.TryGetValue(memberRequest, out var memberRead)
                    && SimMessages.TryReadGroupMembersReply(packet.Body, agent, memberRead.Group, memberRequest, out var memberTotal, out var members))
                {
                    memberRead.AddPage(memberTotal, members);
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

        private void PublishGroupInvitation(SimInstantMessage message, ReadOnlySpan<byte> bucket, Guid ownAgent, Guid auxId)
        {
            // A row of ReadOfflineMsgs can come without the group mark: the sender is then the resident who invites and
            // the group is in asset_id (group_id = from_group ? from_id : aux_id, llimprocessing.cpp:870).
            var group = message.FromGroup ? message.Sender : auxId;
            if (message.Recipient != ownAgent
                || group == Guid.Empty
                || (message.FromGroup == false && IsMuted(group, null, ObjectMuteFlags.DontMuteTextChat))
                || !SimMessages.TryReadGroupInvitation(bucket, out var fee, out var role))
            {
                return;
            }

            // Offline invitations carry no session id; the group id is the only stable response key and the viewer
            // answers them through AcceptGroupInvite/DeclineGroupInvite (llimprocessing.cpp:870-873).
            var pendingId = message.Conversation != Guid.Empty ? message.Conversation : group;
            var invite = new GroupInvitationEvent(group, message.Conversation, role, message.SenderName, message.Text, fee)
            {
                PendingId = pendingId,
                IsOffline = message.IsOffline,
            };
            if (_groupInvitations.Count < 128 && _groupInvitations.TryAdd(pendingId, invite))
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

        private bool CompleteGroupStart(Guid temporary, Guid session, bool success, string? error = null)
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
                pending.TrySetException(new GroupException("GroupChatStartRejected") { Detail = error });
            }

            return true;
        }

        /// <summary>Applies the deprecated UDP AgentGroupDataUpdate rows like the EventQueueGet form.</summary>
        private void ObserveGroupDataUpdate(Packet packet, Guid ownAgent)
        {
            if (SimMessages.TryReadAgentGroupDataUpdate(packet.Body, ownAgent, out var rows) == false)
            {
                return;
            }

            foreach (var row in rows)
            {
                if (row.GroupId == Guid.Empty)
                {
                    continue;
                }

                var membership = new GroupMembershipEvent(row.GroupId, row.Name)
                {
                    InsigniaId = row.InsigniaId,
                    GroupPowers = row.Powers,
                    AcceptNotices = row.AcceptNotices,
                    Contribution = row.Contribution,
                };
                _groupMemberships[row.GroupId] = membership;
                _events.TryWrite(membership);
            }
        }

        /// <summary>Applies the deprecated UDP AgentDropGroup form.</summary>
        private void ObserveGroupDrop(Packet packet, Guid ownAgent)
        {
            if (SimMessages.TryReadAgentDropGroup(packet.Body, ownAgent, out var group) == true)
            {
                ApplyGroupMembershipEnded(group);
            }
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

            ApplyGroupMembershipEnded(group);
        }

        /// <summary>
        /// The grid tells an ejected member only in words: no AgentDropGroup follows (live, 2026-12-24). Anyone can send
        /// those words, so the membership ends only when the roster no longer has this account.
        /// </summary>
        private void ObserveGroupEjection(string text)
        {
            const string prefix = "You have been ejected from '";
            if (text.StartsWith(prefix, StringComparison.Ordinal) == false || _regionContext is not { } context)
            {
                return;
            }

            foreach (var membership in _groupMemberships.Values.Where(membership => text.AsSpan(prefix.Length).StartsWith(membership.Name + "' by ", StringComparison.Ordinal)))
            {
                if (_groupEjectionChecks.TryAdd(membership.GroupId, 0))
                {
                    _ = Task.Run(() => ConfirmGroupEjectionAsync(membership.GroupId, context.Token));
                }
            }
        }

        private async Task ConfirmGroupEjectionAsync(Guid group, CancellationToken token)
        {
            try
            {
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    await Task.Delay(TimeSpan.FromSeconds(attempt == 0 ? 1 : 5), _services.Time, token).ConfigureAwait(false);
                    var members = await GetGroupMembersAsync(group, token).ConfigureAwait(false);
                    if (members.Count > 0 && members.All(member => member.AgentId != AgentId))
                    {
                        WriteInbox(new GroupEjectionConfirmed(group));
                        return;
                    }
                }
            }
            catch (Exception error) when (error is GridException or GroupException or OperationCanceledException or InvalidOperationException or TimeoutException)
            {
                // Not confirmed: the group stays until the next sign-in, as in the official viewer
            }
            finally
            {
                _groupEjectionChecks.TryRemove(group, out _);
            }
        }

        private void ApplyGroupMembershipEnded(Guid group)
        {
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

        private sealed record GroupEjectionConfirmed(Guid Group) : Input;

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

        private sealed class GroupMemberRead(Guid group)
        {
            private readonly Dictionary<Guid, SimGroupMember> _rows = [];
            private int _total;

            public Guid Group { get; } = group;

            public TaskCompletionSource<IReadOnlyList<SimGroupMember>> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public void AddPage(int total, IReadOnlyList<SimGroupMember> members)
            {
                if (Reply.Task.IsCompleted == true)
                {
                    return;
                }

                _total = total;
                foreach (var member in members)
                {
                    if (member.AgentId != Guid.Empty)
                    {
                        _rows[member.AgentId] = member;
                    }
                }

                if (_rows.Count == _total)
                {
                    Reply.TrySetResult(Array.AsReadOnly(_rows.Values.ToArray()));
                }
            }
        }
    }
}
