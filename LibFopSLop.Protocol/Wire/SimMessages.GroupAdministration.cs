namespace LibFopSLop.Protocol.Wire
{
    public sealed record GroupSettings(string Charter, bool ShowInSearch, Guid InsigniaId, int EnrollmentFee, bool OpenEnrollment, bool AllowPublish, bool MaturePublish);

    public sealed record GroupProfile(Guid Id, string Name, Guid FounderId, Guid OwnerRoleId, GroupSettings Settings, string MemberTitle, ulong Powers, int MemberCount, int RoleCount, int Balance);

    public readonly record struct GroupRoleMember(Guid RoleId, Guid AgentId);

    public sealed record GroupNoticeSummary(Guid Id, DateTimeOffset SentAt, string SenderName, string Subject, bool HasAttachment, byte AssetType);

    public static partial class SimMessages
    {
        private const uint MaxGroupRolePairs = 100000;

        private enum RoleMembershipChange : uint
        {
            Add = 0,
            Remove = 1,
        }

        internal static bool TryReadGroupProfile(ReadOnlySpan<byte> body, Guid agent, Guid group, out GroupProfile? profile)
        {
            profile = null;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var recipient) == false
                || recipient != agent
                || reader.TryGuid(out var groupId) == false
                || groupId != group
                || reader.TryString8(out var name) == false
                || reader.TryString16(out var charter) == false
                || reader.TryBool(out var show) == false
                || reader.TryString8(out var title) == false
                || reader.TryUInt64(out var powers) == false
                || reader.TryGuid(out var insignia) == false
                || reader.TryGuid(out var founder) == false
                || reader.TryInt32(out var fee) == false
                || reader.TryBool(out var open) == false
                || reader.TryInt32(out var balance) == false
                || reader.TryInt32(out var members) == false
                || reader.TryInt32(out var roles) == false
                || reader.TryBool(out var publish) == false
                || reader.TryBool(out var mature) == false
                || reader.TryGuid(out var ownerRole) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            var settings = new GroupSettings(charter, show, insignia, fee, open, publish, mature);
            profile = new GroupProfile(group, name, founder, ownerRole, settings, title, powers, members, roles, balance);
            return true;
        }

        internal static bool TryReadGroupRoleMembers(ReadOnlySpan<byte> body, Guid agent, Guid group, Guid request, out uint total,
            out GroupRoleMember[] pairs, out int blockCount)
        {
            total = 0;
            pairs = [];
            blockCount = 0;
            var reader = new FieldReader(body);
            if (TryReadGroupReplyIds(ref reader, agent, group, request) == false
                || reader.TryUInt32(out var pairTotal) == false
                || reader.TryBlockCount(out var count) == false
                || reader.Remaining != count * (2 * GuidSize))
            {
                return false;
            }

            total = pairTotal;
            if (total > MaxGroupRolePairs)
            {
                return false;
            }

            // The viewer processes every packet even when TotalPairs is lower than the block count and skips
            // rows whose role or member id is null (llgroupmgr.cpp:1287-1325); the block count still advances
            // the completion counter.
            blockCount = count;
            var rows = new List<GroupRoleMember>(count);
            for (var i = 0; i < count; i++)
            {
                if (reader.TryGuid(out var role) == false || reader.TryGuid(out var member) == false)
                {
                    return false;
                }

                if (role != Guid.Empty && member != Guid.Empty)
                {
                    rows.Add(new GroupRoleMember(role, member));
                }
            }

            pairs = rows.ToArray();
            return true;
        }

        internal static byte[] EjectGroupMember(Guid agent, Guid session, Guid group, Guid member)
        {
            var body = AgentBody(agent, session, GuidSize + BlockCountSize + GuidSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(group);
            writer.BlockCount(1); // EjectData
            writer.Guid(member);
            return body;
        }

        internal static bool TryReadGroupNoticePage(ReadOnlySpan<byte> body, out GroupNoticeSummary[] notices)
        {
            notices = [];
            var reader = new FieldReader(body);
            if (reader.TryGuid(out _) == false // AgentID
                || reader.TryGuid(out _) == false // GroupID
                || reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var rows = new GroupNoticeSummary[count];
            for (var i = 0; i < rows.Length; i++)
            {
                if (reader.TryGuid(out var id) == false
                    || reader.TryUInt32(out var timestamp) == false
                    || reader.TryString16(out var sender) == false
                    || reader.TryString16(out var subject) == false
                    || reader.TryUInt8(out var attachment) == false
                    || attachment > 1
                    || reader.TryUInt8(out var assetType) == false)
                {
                    return false;
                }

                if (id == Guid.Empty && rows.Length != 1)
                {
                    return false;
                }

                rows[i] = new GroupNoticeSummary(id, DateTimeOffset.FromUnixTimeSeconds(timestamp), sender, subject, attachment != 0, assetType);
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            if (rows.Length != 1 || rows[0].Id != Guid.Empty)
            {
                notices = rows;
            }

            return true;
        }

        internal static byte[] GroupRoleMembership(Guid agent, Guid session, Guid group, Guid role, Guid member, bool add)
        {
            var body = AgentBody(agent, session, GuidSize + BlockCountSize + 2 * GuidSize + sizeof(uint));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(group);
            writer.BlockCount(1); // RoleChange
            writer.Guid(role);
            writer.Guid(member);
            writer.UInt32((uint)(add ? RoleMembershipChange.Add : RoleMembershipChange.Remove));
            return body;
        }

        internal static byte[] GroupRoleUpdate(Guid agent, Guid session, Guid group, Guid role, string name, string description, string title, ulong powers, byte change)
        {
            const int fixedFields = GuidSize + BlockCountSize + GuidSize + 3 * sizeof(byte) + sizeof(ulong) + sizeof(byte);
            var body = AgentBody(agent, session, fixedFields + StringPayloadSize(name) + StringPayloadSize(description) + StringPayloadSize(title));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(group);
            writer.BlockCount(1); // RoleData
            writer.Guid(role);
            writer.String8(name);
            writer.String8(description);
            writer.String8(title);
            writer.UInt64(powers);
            writer.UInt8(change);
            return body;
        }

        internal static byte[] UpdateGroupSettings(Guid agent, Guid session, Guid group, GroupSettings settings)
        {
            const int fixedFields = 2 * GuidSize + sizeof(ushort) + sizeof(int) + 4 * sizeof(byte);
            var body = AgentBody(agent, session, fixedFields + StringPayloadSize(settings.Charter));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(group);
            writer.String16(settings.Charter);
            writer.Bool(settings.ShowInSearch);
            writer.Guid(settings.InsigniaId);
            writer.Int32(settings.EnrollmentFee);
            writer.Bool(settings.OpenEnrollment);
            writer.Bool(settings.AllowPublish);
            writer.Bool(settings.MaturePublish);
            return body;
        }
    }
}
