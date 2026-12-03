using System.Buffers.Binary;

namespace LibFopSLop.Protocol.Wire
{
    public sealed record SimGroupRole(Guid Id, string Name, string Title, string Description, ulong Powers, uint MemberCount);

    public sealed record SimGroupTitle(Guid RoleId, string Title, bool Selected);

    public sealed record SimGroupMember(Guid AgentId, int Contribution, string OnlineStatus, ulong Powers, string Title, bool IsOwner);

    /// <summary>CreateGroupReply fields; Message is the server's rejection text.</summary>
    public sealed record SimCreateGroupReply(Guid AgentId, Guid GroupId, bool Success, string Message);

    /// <summary>JoinGroupReply fields.</summary>
    public sealed record SimJoinGroupReply(Guid AgentId, Guid GroupId, bool Success);

    public sealed record SimActiveGroup(Guid GroupId, string FirstName, string LastName, string GroupTitle, ulong GroupPowers, string GroupName);

    public static partial class SimMessages
    {
        public static byte[] GroupRequest(Guid agent, Guid session, Guid group, Guid? request = null)
        {
            var body = AgentBody(agent, session, request.HasValue ? 2 * GuidSize : GuidSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(group);
            if (request is { } id)
            {
                writer.Guid(id);
            }

            return body;
        }

        public static byte[] InviteGroup(Guid agent, Guid session, Guid group, Guid invitee, Guid role)
        {
            var body = AgentBody(agent, session, 3 * GuidSize + BlockCountSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(group);
            writer.BlockCount(1); // InviteData
            writer.Guid(invitee);
            writer.Guid(role);
            return body;
        }

        public static bool TryReadLeaveGroupReply(ReadOnlySpan<byte> body, Guid agent, out Guid group, out bool success)
        {
            group = Guid.Empty;
            success = false;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var recipient) == false
                || recipient != agent
                || reader.TryGuid(out var groupId) == false
                || reader.TryUInt8(out var accepted) == false
                || accepted > 1
                || reader.AtEnd == false)
            {
                return false;
            }

            group = groupId;
            success = accepted != 0;
            return group != Guid.Empty;
        }

        public static bool TryReadGroupNotice(ReadOnlySpan<byte> bucket, out Guid group, out bool hasAttachment)
        {
            group = Guid.Empty;
            hasAttachment = false;
            if (bucket.Length < 19 || bucket[^1] != 0)
            {
                return false;
            }

            group = ReadGuid(bucket[2..]);
            hasAttachment = bucket[0] != 0;
            return group != Guid.Empty;
        }

        public static bool TryReadGroupInvitation(ReadOnlySpan<byte> bucket, out int fee, out Guid role)
        {
            fee = 0;
            role = Guid.Empty;
            if (bucket.Length != 20)
            {
                return false;
            }

            fee = BinaryPrimitives.ReadInt32BigEndian(bucket);
            role = ReadGuid(bucket[4..]);
            return fee >= 0;
        }

        public static bool TryReadActiveGroup(ReadOnlySpan<byte> body, Guid agent, out Guid group)
        {
            group = Guid.Empty;
            if (TryReadActiveGroupDetails(body, agent, out var details) == false)
            {
                return false;
            }

            group = details.GroupId;
            return true;
        }

        public static bool TryReadActiveGroupDetails(ReadOnlySpan<byte> body, Guid agent, out SimActiveGroup group)
        {
            group = default!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var recipient) == false
                || recipient != agent
                || reader.TryString8(out var firstName) == false
                || reader.TryString8(out var lastName) == false
                || reader.TryString8(out var title) == false
                || reader.TryGuid(out var groupId) == false
                || reader.TryUInt64(out var powers) == false
                || reader.TryString8(out var groupName) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            group = new SimActiveGroup(groupId, firstName, lastName, title, powers, groupName);
            return true;
        }

        internal readonly record struct SimGroupMembershipRow(Guid GroupId, ulong Powers, bool AcceptNotices, Guid InsigniaId, int Contribution, string Name);

        /// <summary>
        /// Reads the deprecated UDP AgentGroupDataUpdate rows the viewer still registers (llagent.cpp:3673-3715,
        /// llstartup.cpp:3049-3050); current simulators normally deliver the same rows through EventQueueGet.
        /// </summary>
        internal static bool TryReadAgentGroupDataUpdate(ReadOnlySpan<byte> body, Guid agent, out SimGroupMembershipRow[] rows)
        {
            rows = [];
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var agentId) == false || agentId != agent || reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var parsed = new SimGroupMembershipRow[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryGuid(out var group) == false
                    || reader.TryUInt64(out var powers) == false
                    || reader.TryBool(out var acceptNotices) == false
                    || reader.TryGuid(out var insignia) == false
                    || reader.TryInt32(out var contribution) == false
                    || reader.TryString8(out var name) == false)
                {
                    return false;
                }

                parsed[index] = new SimGroupMembershipRow(group, powers, acceptNotices, insignia, contribution, name);
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            rows = parsed;
            return true;
        }

        /// <summary>Reads the deprecated UDP AgentDropGroup body for this agent.</summary>
        internal static bool TryReadAgentDropGroup(ReadOnlySpan<byte> body, Guid agent, out Guid group)
        {
            group = Guid.Empty;
            var reader = new FieldReader(body);
            return reader.TryGuid(out var agentId) == true && agentId == agent
                && reader.TryGuid(out group) == true && reader.AtEnd == true;
        }

        internal static byte[] CreateGroupRequest(
            Guid agent,
            Guid session,
            string name,
            string charter,
            bool showInList,
            Guid insignia,
            int membershipFee,
            bool openEnrollment,
            bool allowPublish,
            bool maturePublish)
        {
            ArgumentNullException.ThrowIfNull(name);
            ArgumentNullException.ThrowIfNull(charter);
            var nameSize = StringPayloadSize(name, terminateEmpty: true);
            var charterSize = StringPayloadSize(charter);
            if (nameSize > byte.MaxValue || charterSize > ushort.MaxValue)
            {
                throw new ArgumentException("The group name or charter exceeds its wire field.");
            }

            var body = AgentBody(
                agent,
                session,
                sizeof(byte) + nameSize + sizeof(ushort) + charterSize + sizeof(byte)
                + GuidSize + sizeof(int) + 3 * sizeof(byte));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.String8(name, terminateEmpty: true);
            writer.String16(charter);
            writer.Bool(showInList);
            writer.Guid(insignia);
            writer.Int32(membershipFee);
            writer.Bool(openEnrollment);
            writer.Bool(allowPublish);
            writer.Bool(maturePublish);
            return body;
        }

        internal static bool TryReadCreateGroupReply(ReadOnlySpan<byte> body, out SimCreateGroupReply reply)
        {
            reply = default!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var agent) == false
                || reader.TryGuid(out var group) == false
                || reader.TryBool(out var success) == false
                || reader.TryString8(out var message) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            reply = new SimCreateGroupReply(agent, group, success, message);
            return true;
        }

        internal static byte[] JoinGroupRequest(Guid agent, Guid session, Guid group)
        {
            var body = AgentBody(agent, session, GuidSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(group);
            return body;
        }

        internal static bool TryReadJoinGroupReply(ReadOnlySpan<byte> body, out SimJoinGroupReply reply)
        {
            reply = default!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var agent) == false
                || reader.TryGuid(out var group) == false
                || reader.TryBool(out var success) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            reply = new SimJoinGroupReply(agent, group, success);
            return true;
        }

        internal static byte[] GroupMembersRequest(Guid agent, Guid session, Guid group, Guid request)
        {
            var body = AgentBody(agent, session, 2 * GuidSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(group);
            writer.Guid(request);
            return body;
        }

        internal static bool TryReadGroupMembersReply(ReadOnlySpan<byte> body, Guid agent, Guid group, Guid request, out int total, out IReadOnlyList<SimGroupMember> members)
        {
            total = 0;
            members = Array.Empty<SimGroupMember>();
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var recipient) == false
                || recipient != agent
                || reader.TryGuid(out var groupId) == false
                || groupId != group
                || reader.TryGuid(out var requestId) == false
                || requestId != request
                || reader.TryInt32(out var memberTotal) == false)
            {
                return false;
            }

            // The viewer reads MemberData only when MemberCount is positive; a zero-count page is a completed empty roster,
            // even if the dataserver leaves placeholder MemberData rows in the packet.
            if (memberTotal <= 0)
            {
                total = memberTotal;
                return true;
            }

            if (reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var rows = new SimGroupMember[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryGuid(out var member) == false
                    || reader.TryInt32(out var contribution) == false
                    || reader.TryString8(out var online) == false
                    || reader.TryUInt64(out var powers) == false
                    || reader.TryString8(out var title) == false
                    || reader.TryBool(out var owner) == false)
                {
                    return false;
                }

                rows[index] = new SimGroupMember(member, contribution, online, powers, title, owner);
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            total = memberTotal;
            members = Array.AsReadOnly(rows);
            return true;
        }

        public static bool TryReadGroupRoles(ReadOnlySpan<byte> body, Guid agent, Guid group, Guid request, out int total, out SimGroupRole[] roles)
        {
            total = 0;
            roles = [];
            var reader = new FieldReader(body);
            if (TryReadGroupReplyIds(ref reader, agent, group, request) == false
                || reader.TryInt32(out var roleTotal) == false
                || reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            total = roleTotal;
            roles = new SimGroupRole[count];
            for (var i = 0; i < roles.Length; i++)
            {
                if (reader.TryGuid(out var role) == false
                    || reader.TryString8(out var name) == false
                    || reader.TryString8(out var title) == false
                    || reader.TryString8(out var description) == false
                    || reader.TryUInt64(out var powers) == false
                    || reader.TryUInt32(out var members) == false)
                {
                    return false;
                }

                roles[i] = new(role, name, title, description, powers, members);
            }

            return total >= roles.Length && reader.AtEnd;
        }

        public static bool TryReadGroupTitles(ReadOnlySpan<byte> body, Guid agent, Guid group, Guid request, out SimGroupTitle[] titles)
        {
            titles = [];
            var reader = new FieldReader(body);
            if (TryReadGroupReplyIds(ref reader, agent, group, request) == false || reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var rows = new List<SimGroupTitle>(count);
            for (var i = 0; i < count; i++)
            {
                if (reader.TryString8(out var title) == false
                    || reader.TryGuid(out var role) == false
                    || reader.TryBool(out var selected) == false)
                {
                    return false;
                }

                if (title.Length > 0)
                {
                    rows.Add(new(role, title, selected));
                }
            }

            titles = rows.ToArray();
            return reader.AtEnd;
        }

        private static bool TryReadGroupReplyIds(ref FieldReader reader, Guid agent, Guid group, Guid request)
        {
            return reader.TryGuid(out var recipient)
                && recipient == agent
                && reader.TryGuid(out var groupId)
                && groupId == group
                && reader.TryGuid(out var requestId)
                && requestId == request;
        }
    }
}
