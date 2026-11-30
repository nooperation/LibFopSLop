using System.Collections.Concurrent;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed class GroupAdministration(
        Func<LoginData> getLogin,
        Func<CancellationToken> getRegionToken,
        Func<MessageId, Guid, Guid, CancellationToken, Task> queueCommand,
        Func<MessageId, byte[], CancellationToken, Task> queuePacket,
        Action<ClientEvent> publish,
        Func<Guid, IReadOnlyCollection<Guid>> getKnownMembers)
    {
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource<GroupProfile>> _groupProfiles = new();
        private readonly ConcurrentDictionary<Guid, TaskCompletionSource<bool>> _groupEjects = new();
        private readonly ConcurrentDictionary<Guid, RoleMemberRead> _groupRoleMembers = new();

        public Task<GroupProfile> GetGroupProfileAsync(Guid group, CancellationToken token)
        {
            return RequestGroupReplyAsync(_groupProfiles, group, stop => queueCommand(MessageId.GroupProfileRequest, group, default, stop), token);
        }

        public async Task<IReadOnlyList<GroupRoleMember>> GetGroupRoleMembersAsync(Guid group, CancellationToken token)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(getRegionToken(), token);
            var request = Guid.NewGuid();
            var read = new RoleMemberRead(group, getKnownMembers);
            _groupRoleMembers[request] = read;
            try
            {
                await queueCommand(MessageId.GroupRoleMembersRequest, group, request, stop.Token).ConfigureAwait(false);
                return await read.Reply.Task.WaitAsync(TimeSpan.FromSeconds(15), stop.Token).ConfigureAwait(false);
            }
            finally
            {
                _groupRoleMembers.TryRemove(request, out _);
            }
        }

        public async Task EjectGroupMemberAsync(Guid group, Guid member, CancellationToken token)
        {
            var login = getLogin();
            if (member == login.Agent)
            {
                throw new GroupException("UseLeaveGroupForSelf");
            }

            var body = SimMessages.EjectGroupMember(login.Agent, login.Session, group, member);
            if (await RequestGroupReplyAsync(_groupEjects, group, stop => queuePacket(MessageId.EjectGroupMemberRequest, body, stop), token).ConfigureAwait(false) == false)
            {
                throw new GroupException("GroupEjectRejected");
            }
        }

        public Task SelectGroupTitleAsync(Guid group, Guid role, CancellationToken token)
        {
            var login = getLogin();
            return queuePacket(MessageId.GroupTitleUpdate, SimMessages.GroupRequest(login.Agent, login.Session, group, role), token);
        }

        public Task SetGroupRoleMembershipAsync(Guid group, Guid role, Guid member, bool add, CancellationToken token)
        {
            var login = getLogin();
            return queuePacket(MessageId.GroupRoleChanges, SimMessages.GroupRoleMembership(login.Agent, login.Session, group, role, member, add), token);
        }

        public Task WriteGroupRoleAsync(Guid group, Guid role, string name, string description, string title, ulong powers, byte change, CancellationToken token)
        {
            var login = getLogin();
            return queuePacket(MessageId.GroupRoleUpdate, SimMessages.GroupRoleUpdate(login.Agent, login.Session, group, role, name, description, title, powers, change), token);
        }

        public Task UpdateGroupSettingsAsync(Guid group, GroupSettings settings, CancellationToken token)
        {
            var login = getLogin();
            return queuePacket(MessageId.UpdateGroupInfo, SimMessages.UpdateGroupSettings(login.Agent, login.Session, group, settings), token);
        }

        private async Task<T> RequestGroupReplyAsync<T>(ConcurrentDictionary<Guid, TaskCompletionSource<T>> pending, Guid group, Func<CancellationToken, Task> send, CancellationToken token)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(getRegionToken(), token);
            var reply = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (pending.TryAdd(group, reply) == false)
            {
                throw new GroupException("GroupRequestInProgress");
            }

            try
            {
                await send(stop.Token).ConfigureAwait(false);
                return await reply.Task.WaitAsync(TimeSpan.FromSeconds(20), stop.Token).ConfigureAwait(false);
            }
            finally
            {
                pending.TryRemove(group, out _);
            }
        }

        public void HandleReply(Packet packet, Guid agent)
        {
            var body = packet.Body.AsSpan();
            if (body.Length < 32 || new Guid(body[..16], bigEndian: true) != agent)
            {
                return;
            }

            var group = new Guid(body.Slice(16, 16), bigEndian: true);
            switch (packet.Message)
            {
                case MessageId.GroupNoticesListReply when group != Guid.Empty:
                    if (SimMessages.TryReadGroupNoticePage(body, out var notices))
                    {
                        publish(new GroupNoticePageEvent(group, Array.AsReadOnly(notices)));
                    }

                    break;
                case MessageId.GroupProfileReply when _groupProfiles.TryGetValue(group, out var profile):
                    if (SimMessages.TryReadGroupProfile(body, agent, group, out var value) && value is not null)
                    {
                        profile.TrySetResult(value);
                    }

                    break;
                case MessageId.EjectGroupMemberReply when _groupEjects.TryGetValue(group, out var eject):
                    if (SimMessages.TryReadLeaveGroupReply(body, agent, out _, out var success))
                    {
                        eject.TrySetResult(success);
                    }

                    break;
                case MessageId.GroupRoleMembersReply when body.Length >= 48:
                    var request = new Guid(body.Slice(32, 16), bigEndian: true);
                    if (_groupRoleMembers.TryGetValue(request, out var read)
                        && SimMessages.TryReadGroupRoleMembers(body, agent, read.Group, request, out var total, out var pairs, out var blocks))
                    {
                        read.AddPage(total, pairs, blocks);
                    }

                    break;
            }
        }

        private sealed class RoleMemberRead(Guid group, Func<Guid, IReadOnlyCollection<Guid>> getKnownMembers)
        {
            private readonly HashSet<GroupRoleMember> _pairs = [];
            private readonly Func<Guid, IReadOnlyCollection<Guid>> _getKnownMembers = getKnownMembers;
            private uint _total;
            private int _received;

            public Guid Group { get; } = group;

            public TaskCompletionSource<IReadOnlyList<GroupRoleMember>> Reply { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public void AddPage(uint total, GroupRoleMember[] pairs, int blocks)
            {
                if (Reply.Task.IsCompleted == true)
                {
                    return;
                }

                _total = total;
                if (total > 0)
                {
                    // The viewer counts received blocks, including rows it skipped for null ids; with TotalPairs=0
                    // it ignores MemberData entirely (llgroupmgr.cpp:1289-1325).
                    _received += blocks;
                    _pairs.UnionWith(pairs);
                }
                if (_received != _total)
                {
                    return;
                }

                // Once complete the viewer gives every known group member the Everyone role (llgroupmgr.cpp:1327-1345).
                foreach (var member in _getKnownMembers(Group))
                {
                    _pairs.Add(new GroupRoleMember(Guid.Empty, member));
                }

                Reply.TrySetResult(Array.AsReadOnly(_pairs.ToArray()));
            }
        }
    }
}
