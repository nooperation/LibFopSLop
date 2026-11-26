using System.Buffers.Binary;

namespace LibFopSLop.Protocol.Wire
{
    public sealed record SimGroupRole(Guid Id, string Name, string Title, string Description, ulong Powers, uint MemberCount);

    public sealed record SimGroupTitle(Guid RoleId, string Title, bool Selected);

    public static partial class SimMessages
    {
        public static byte[] GroupRequest(Guid agent, Guid session, Guid group, Guid? request = null)
        {
            var body = AgentBody(agent, session, request.HasValue ? 32 : 16);
            WriteGuid(body.AsSpan(32), group);
            if (request is { } id)
            {
                WriteGuid(body.AsSpan(48), id);
            }

            return body;
        }

        public static byte[] InviteGroup(Guid agent, Guid session, Guid group, Guid invitee, Guid role)
        {
            var body = AgentBody(agent, session, 49);
            WriteGuid(body.AsSpan(32), group);
            body[48] = 1;
            WriteGuid(body.AsSpan(49), invitee);
            WriteGuid(body.AsSpan(65), role);
            return body;
        }

        public static bool TryReadLeaveGroupReply(ReadOnlySpan<byte> body, Guid agent, out Guid group, out bool success)
        {
            group = Guid.Empty;
            success = false;
            if (body.Length != 33 || ReadGuid(body) != agent || body[32] > 1)
            {
                return false;
            }

            group = ReadGuid(body[16..]);
            success = body[32] != 0;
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
            if (body.Length < 16 || ReadGuid(body) != agent || !TryReadField(ref body, 16, 1, out _) || !TryReadField(ref body, 0, 1, out _) || !TryReadField(ref body, 0, 1, out _))
            {
                return false;
            }

            if (body.Length < 24)
            {
                return false;
            }

            group = ReadGuid(body);
            return TryReadField(ref body, 24, 1, out _) && body.IsEmpty;
        }

        public static bool TryReadGroupRoles(ReadOnlySpan<byte> body, Guid agent, Guid group, Guid request, out int total, out SimGroupRole[] roles)
        {
            total = 0;
            roles = [];
            if (body.Length < 53 || !MatchesGroupReply(body, agent, group, request))
            {
                return false;
            }

            total = BinaryPrimitives.ReadInt32LittleEndian(body[48..]);
            roles = new SimGroupRole[body[52]];
            body = body[53..];
            for (var i = 0; i < roles.Length; i++)
            {
                var row = body;
                if (!TryReadField(ref body, 16, 1, out var name) || !TryReadField(ref body, 0, 1, out var title) || !TryReadField(ref body, 0, 1, out var description) || body.Length < 12)
                {
                    return false;
                }

                roles[i] = new(ReadGuid(row), ReadString(name), ReadString(title), ReadString(description),
                    BinaryPrimitives.ReadUInt64LittleEndian(body), BinaryPrimitives.ReadUInt32LittleEndian(body[8..]));
                body = body[12..];
            }

            return total >= roles.Length && body.IsEmpty;
        }

        public static bool TryReadGroupTitles(ReadOnlySpan<byte> body, Guid agent, Guid group, Guid request, out SimGroupTitle[] titles)
        {
            titles = [];
            if (body.Length < 49 || !MatchesGroupReply(body, agent, group, request))
            {
                return false;
            }

            titles = new SimGroupTitle[body[48]];
            body = body[49..];
            for (var i = 0; i < titles.Length; i++)
            {
                if (!TryReadField(ref body, 0, 1, out var title) || body.Length < 17)
                {
                    return false;
                }

                titles[i] = new(ReadGuid(body), ReadString(title), body[16] != 0);
                body = body[17..];
            }

            return body.IsEmpty;
        }

        private static bool MatchesGroupReply(ReadOnlySpan<byte> body, Guid agent, Guid group, Guid request) =>
            ReadGuid(body) == agent && ReadGuid(body[16..]) == group && ReadGuid(body[32..]) == request;
    }
}
