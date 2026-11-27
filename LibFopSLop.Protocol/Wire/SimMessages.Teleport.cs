using System.Numerics;

namespace LibFopSLop.Protocol.Wire
{
    public sealed record SimLocalTeleport(Guid AgentId, uint LocationId, Vector3 Position, Vector3 LookAt, uint Flags);
    public sealed record SimTeleportFailure(Guid AgentId, string Reason)
    {
        public override string ToString()
        {
            return nameof(SimTeleportFailure);
        }
    }

    public static partial class SimMessages
    {
        public static byte[] TeleportWithinRegion(Guid agentId, Guid sessionId, ulong regionHandle, Vector3 position, Vector3 lookAt)
        {
            var body = AgentBody(agentId, sessionId, sizeof(ulong) + 2 * VectorSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt64(regionHandle);
            writer.Vector(position);
            writer.Vector(lookAt);
            return body;
        }

        public static bool TryReadLocalTeleport(ReadOnlySpan<byte> body, out SimLocalTeleport teleport)
        {
            teleport = null!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var agent) == false || reader.TryUInt32(out var location) == false
                || reader.TryVector(out var position) == false || reader.TryVector(out var lookAt) == false
                || reader.TryUInt32(out var flags) == false || reader.AtEnd == false)
            {
                return false;
            }
            teleport = new SimLocalTeleport(agent, location, position, lookAt, flags);
            return true;
        }

        public static bool TryReadTeleportFailure(ReadOnlySpan<byte> body, out SimTeleportFailure failure)
        {
            failure = null!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var agent) == false || reader.TryString8(out var reason) == false)
            {
                return false;
            }
            if (reader.AtEnd == false)
            {
                if (reader.TryBlockCount(out var alerts) == false)
                {
                    return false;
                }
                for (var index = 0; index < alerts; index++)
                {
                    if (reader.TryString8(out var ignoredMessageId) == false || reader.TryString8(out var ignoredExtraParameters) == false)
                    {
                        return false;
                    }
                }
            }
            if (reader.AtEnd == false)
            {
                return false;
            }
            failure = new SimTeleportFailure(agent, reason);
            return true;
        }
    }
}
