using System.Buffers.Binary;

namespace LibFopSLop.Protocol.Wire
{
    public sealed record SimGroupRole(Guid Id, string Name, string Title, string Description, ulong Powers, uint MemberCount);

    public sealed record SimGroupTitle(Guid RoleId, string Title, bool Selected);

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
            group = default;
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
