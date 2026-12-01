using System.Buffers.Binary;

namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        internal static byte[] RequestObjectPropertiesFamily(Guid agent, Guid session, Guid objectId, uint requestFlags)
        {
            var body = AgentBody(agent, session, sizeof(uint) + GuidSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt32(requestFlags);
            writer.Guid(objectId);
            return body;
        }

        internal static bool TryReadObjectPropertiesFamily(ReadOnlySpan<byte> body, out SimObjectPropertiesFamily family)
        {
            family = default;
            var reader = new FieldReader(body);
            if (reader.TryUInt32(out var requestFlags) == false
                || reader.TryGuid(out var objectId) == false
                || reader.TryGuid(out var ownerId) == false
                || reader.TryGuid(out var groupId) == false
                || reader.TryUInt32(out var baseMask) == false
                || reader.TryUInt32(out var ownerMask) == false
                || reader.TryUInt32(out var groupMask) == false
                || reader.TryUInt32(out var everyoneMask) == false
                || reader.TryUInt32(out var nextOwnerMask) == false
                || reader.TryInt32(out var ownershipCost) == false
                || reader.TryUInt8(out var saleType) == false
                || reader.TryInt32(out var salePrice) == false
                || reader.TryUInt32(out var category) == false
                || reader.TryGuid(out var lastOwnerId) == false
                || reader.TryString8(out var name) == false
                || reader.TryString8(out var description) == false)
            {
                return false;
            }

            family = new SimObjectPropertiesFamily(
                requestFlags,
                objectId,
                ownerId,
                groupId,
                baseMask,
                ownerMask,
                groupMask,
                everyoneMask,
                nextOwnerMask,
                ownershipCost,
                saleType,
                salePrice,
                category,
                lastOwnerId,
                name,
                description);
            return true;
        }
    }

    internal readonly record struct SimObjectPropertiesFamily(
        uint RequestFlags,
        Guid ObjectId,
        Guid OwnerId,
        Guid GroupId,
        uint BaseMask,
        uint OwnerMask,
        uint GroupMask,
        uint EveryoneMask,
        uint NextOwnerMask,
        int OwnershipCost,
        byte SaleType,
        int SalePrice,
        uint Category,
        Guid LastOwnerId,
        string Name,
        string Description);
}
