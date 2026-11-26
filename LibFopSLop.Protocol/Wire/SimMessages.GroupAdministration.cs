using System.Buffers.Binary;
using System.Text;

namespace LibFopSLop.Protocol.Wire
{
    public sealed record GroupSettings(string Charter, bool ShowInSearch, Guid InsigniaId, int EnrollmentFee, bool OpenEnrollment, bool AllowPublish, bool MaturePublish);

    public sealed record GroupProfile(Guid Id, string Name, Guid FounderId, Guid OwnerRoleId, GroupSettings Settings, string MemberTitle, ulong Powers, int MemberCount, int RoleCount, int Balance);

    public readonly record struct GroupRoleMember(Guid RoleId, Guid AgentId);

    public sealed record GroupNoticeSummary(Guid Id, DateTimeOffset SentAt, string SenderName, string Subject, bool HasAttachment, byte AssetType);

    public static partial class SimMessages
    {
        internal static bool TryReadGroupProfile(ReadOnlySpan<byte> body, Guid agent, Guid group, out GroupProfile? profile)
        {
            profile = null;
            if (body.Length < 32 || ReadGuid(body) != agent || ReadGuid(body[16..]) != group
                || TryReadField(ref body, 32, 1, out var name) == false
                || TryReadField(ref body, 0, 2, out var charter) == false || body.IsEmpty)
            {
                return false;
            }

            var show = body[0] != 0;
            if (TryReadField(ref body, 1, 1, out var title) == false || body.Length != 75)
            {
                return false;
            }

            var settings = new GroupSettings(ReadString(charter), show, ReadGuid(body[8..]), BinaryPrimitives.ReadInt32LittleEndian(body[40..]),
                body[44] != 0, body[57] != 0, body[58] != 0);
            profile = new GroupProfile(group, ReadString(name), ReadGuid(body[24..]), ReadGuid(body[59..]), settings, ReadString(title),
                BinaryPrimitives.ReadUInt64LittleEndian(body), BinaryPrimitives.ReadInt32LittleEndian(body[49..]),
                BinaryPrimitives.ReadInt32LittleEndian(body[53..]), BinaryPrimitives.ReadInt32LittleEndian(body[45..]));
            return true;
        }

        internal static bool TryReadGroupRoleMembers(ReadOnlySpan<byte> body, Guid agent, Guid group, Guid request, out uint total, out GroupRoleMember[] pairs)
        {
            total = 0;
            pairs = [];
            if (body.Length < 53 || MatchesGroupReply(body, agent, group, request) == false || body.Length != 53 + body[52] * 32)
            {
                return false;
            }

            total = BinaryPrimitives.ReadUInt32LittleEndian(body[48..]);
            if (total > 100000 || total < body[52])
            {
                return false;
            }

            pairs = new GroupRoleMember[body[52]];
            body = body[53..];
            for (var i = 0; i < pairs.Length; i++)
            {
                var member = ReadGuid(body[16..]);
                if (member == Guid.Empty)
                {
                    return false;
                }

                pairs[i] = new GroupRoleMember(ReadGuid(body), member);
                body = body[32..];
            }

            return true;
        }

        internal static byte[] EjectGroupMember(Guid agent, Guid session, Guid group, Guid member)
        {
            var body = AgentBody(agent, session, 33);
            WriteGuid(body.AsSpan(32), group);
            body[48] = 1;
            WriteGuid(body.AsSpan(49), member);
            return body;
        }

        internal static bool TryReadGroupNoticePage(ReadOnlySpan<byte> body, out GroupNoticeSummary[] notices)
        {
            notices = [];
            if (body.Length < 33)
            {
                return false;
            }

            var rows = new GroupNoticeSummary[body[32]];
            body = body[33..];
            for (var i = 0; i < rows.Length; i++)
            {
                var row = body;
                if (TryReadField(ref body, 20, 2, out var sender) == false || TryReadField(ref body, 0, 2, out var subject) == false
                    || body.Length < 2 || body[0] > 1)
                {
                    return false;
                }

                var id = ReadGuid(row);
                if (id == Guid.Empty && rows.Length != 1)
                {
                    return false;
                }

                var timestamp = BinaryPrimitives.ReadUInt32LittleEndian(row[16..]);
                rows[i] = new GroupNoticeSummary(id, DateTimeOffset.FromUnixTimeSeconds(timestamp), ReadString(sender), ReadString(subject), body[0] != 0, body[1]);
                body = body[2..];
            }

            if (rows.Length != 1 || rows[0].Id != Guid.Empty)
            {
                notices = rows;
            }

            return body.IsEmpty;
        }

        internal static byte[] GroupRoleMembership(Guid agent, Guid session, Guid group, Guid role, Guid member, bool add)
        {
            var body = AgentBody(agent, session, 53);
            WriteGuid(body.AsSpan(32), group);
            body[48] = 1;
            WriteGuid(body.AsSpan(49), role);
            WriteGuid(body.AsSpan(65), member);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(81), add ? 0u : 1u);
            return body;
        }

        internal static byte[] GroupRoleUpdate(Guid agent, Guid session, Guid group, Guid role, string name, string description, string title, ulong powers, byte change)
        {
            var body = AgentBody(agent, session, 45 + GroupStringLength(name) + GroupStringLength(description) + GroupStringLength(title));
            WriteGuid(body.AsSpan(32), group);
            body[48] = 1;
            WriteGuid(body.AsSpan(49), role);
            var tail = WriteGroupString(body.AsSpan(65), name, 1);
            tail = WriteGroupString(tail, description, 1);
            tail = WriteGroupString(tail, title, 1);
            BinaryPrimitives.WriteUInt64LittleEndian(tail, powers);
            tail[8] = change;
            return body;
        }

        internal static byte[] UpdateGroupSettings(Guid agent, Guid session, Guid group, GroupSettings settings)
        {
            var body = AgentBody(agent, session, 42 + GroupStringLength(settings.Charter));
            WriteGuid(body.AsSpan(32), group);
            var tail = WriteGroupString(body.AsSpan(48), settings.Charter, 2);
            tail[0] = settings.ShowInSearch ? (byte)1 : (byte)0;
            WriteGuid(tail[1..], settings.InsigniaId);
            BinaryPrimitives.WriteInt32LittleEndian(tail[17..], settings.EnrollmentFee);
            tail[21] = settings.OpenEnrollment ? (byte)1 : (byte)0;
            tail[22] = settings.AllowPublish ? (byte)1 : (byte)0;
            tail[23] = settings.MaturePublish ? (byte)1 : (byte)0;
            return body;
        }

        private static int GroupStringLength(string value) => value.Length == 0 ? 0 : Encoding.UTF8.GetByteCount(value) + 1;

        private static Span<byte> WriteGroupString(Span<byte> buffer, string value, int prefix)
        {
            var count = GroupStringLength(value);
            Encoding.UTF8.GetBytes(value, buffer[prefix..]);
            if (prefix == 1)
            {
                buffer[0] = checked((byte)count);
            }
            else
            {
                BinaryPrimitives.WriteUInt16LittleEndian(buffer, checked((ushort)count));
            }

            return buffer[(prefix + count)..];
        }
    }
}
