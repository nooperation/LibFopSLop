namespace LibFopSLop.Protocol.Wire
{
    public sealed record SimMapRegion(ushort X, ushort Y, string Name, byte Access, uint Flags, byte WaterHeight, byte Agents, Guid ImageId);

    public static partial class SimMessages
    {
        public const uint NamedRegionMapLayer = 2;

        public static byte[] RequestNamedRegion(Guid agentId, Guid sessionId, string name)
        {
            const uint OrdinaryEstateId = 0;
            const bool Godlike = false;
            var body = AgentBody(agentId, sessionId, 2 * sizeof(uint) + sizeof(byte) + sizeof(byte) + StringPayloadSize(name));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt32(NamedRegionMapLayer);
            writer.UInt32(OrdinaryEstateId);
            writer.Bool(Godlike);
            writer.String8(name);
            return body;
        }

        public static bool TryReadMapRegions(ReadOnlySpan<byte> body, out Guid agentId, out uint flags, out SimMapRegion[] regions)
        {
            regions = [];
            flags = default;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out agentId) == false || reader.TryUInt32(out flags) == false || reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var entries = new SimMapRegion[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryUInt16(out var x) == false
                    || reader.TryUInt16(out var y) == false
                    || reader.TryString8(out var name) == false
                    || reader.TryUInt8(out var access) == false
                    || reader.TryUInt32(out var regionFlags) == false
                    || reader.TryUInt8(out var waterHeight) == false
                    || reader.TryUInt8(out var agents) == false
                    || reader.TryGuid(out var imageId) == false)
                {
                    return false;
                }

                entries[index] = new SimMapRegion(x, y, name, access, regionFlags, waterHeight, agents, imageId);
            }
            if (reader.AtEnd == false)
            {
                return false;
            }

            regions = entries;
            return true;
        }
    }
}
