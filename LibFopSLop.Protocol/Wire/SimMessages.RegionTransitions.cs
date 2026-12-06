using System.Buffers.Binary;
using System.Net;
using System.Numerics;

namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        /// <summary>Reads EnableSimulator: the neighbour's region handle, network-order IP and port.</summary>
        internal static bool TryReadEnableSimulator(ReadOnlySpan<byte> body, out SimulatorEndpoint simulator)
        {
            simulator = default;
            if (body.Length < sizeof(ulong) + 6)
            {
                return false;
            }

            var handle = BinaryPrimitives.ReadUInt64LittleEndian(body);
            var address = new IPAddress(body.Slice(8, 4));
            var port = BinaryPrimitives.ReadUInt16BigEndian(body.Slice(12, 2));
            simulator = new SimulatorEndpoint(handle, new IPEndPoint(address, port));
            return body.Length == 14;
        }

        internal static bool TryReadDisableSimulator(ReadOnlySpan<byte> body, out bool acknowledged)
        {
            // DisableSimulator has no blocks, so any payload means a malformed body.
            acknowledged = body.IsEmpty;
            return acknowledged;
        }

        internal static bool TryReadConfirmEnableSimulator(ReadOnlySpan<byte> body, out Guid agent, out Guid session)
        {
            agent = default;
            session = default;
            if (body.Length != AgentDataSize)
            {
                return false;
            }

            agent = ReadGuid(body);
            session = ReadGuid(body[GuidSize..]);
            return true;
        }

        /// <summary>Reads CrossedRegion: the new region's endpoint, handle, seed capability and arrival pose.</summary>
        internal static bool TryReadCrossedRegion(ReadOnlySpan<byte> body, out SimCrossedRegion region)
        {
            region = default;
            if (body.Length < AgentDataSize + 6 + sizeof(ulong))
            {
                return false;
            }

            var agent = ReadGuid(body);
            var session = ReadGuid(body[GuidSize..]);
            var offset = AgentDataSize;
            var address = new IPAddress(body.Slice(offset, 4));
            offset += 4;
            var port = BinaryPrimitives.ReadUInt16BigEndian(body.Slice(offset, 2));
            offset += 2;
            var handle = BinaryPrimitives.ReadUInt64LittleEndian(body.Slice(offset, sizeof(ulong)));
            offset += sizeof(ulong);
            var reader = new FieldReader(body[offset..]);
            if (reader.TryString16(out var seed) == false
                || reader.TryVector(out var position) == false
                || reader.TryVector(out var lookAt) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            region = new SimCrossedRegion(agent, session, new SimulatorEndpoint(handle, new IPEndPoint(address, port)), seed, position, lookAt);
            return true;
        }

        internal static bool TryReadTeleportStart(ReadOnlySpan<byte> body, out uint teleportFlags)
        {
            teleportFlags = 0;
            if (body.Length != sizeof(uint))
            {
                return false;
            }

            teleportFlags = BinaryPrimitives.ReadUInt32LittleEndian(body);
            return true;
        }

        /// <summary>Reads TeleportFinish: the destination endpoint, handle, seed capability and access level.</summary>
        internal static bool TryReadTeleportFinish(ReadOnlySpan<byte> body, out SimTeleportFinish finish)
        {
            finish = default;
            if (body.Length < GuidSize + sizeof(uint) + 6 + sizeof(ulong))
            {
                return false;
            }

            var agent = ReadGuid(body);
            var locationId = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(GuidSize));
            var offset = GuidSize + sizeof(uint);
            var address = new IPAddress(body.Slice(offset, 4));
            offset += 4;
            var port = BinaryPrimitives.ReadUInt16BigEndian(body.Slice(offset, 2));
            offset += 2;
            var handle = BinaryPrimitives.ReadUInt64LittleEndian(body.Slice(offset, sizeof(ulong)));
            offset += sizeof(ulong);
            var reader = new FieldReader(body[offset..]);
            if (reader.TryString16(out var seed) == false
                || reader.TryUInt8(out var simAccess) == false
                || reader.TryUInt32(out var teleportFlags) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            finish = new SimTeleportFinish(agent, locationId, new SimulatorEndpoint(handle, new IPEndPoint(address, port)), seed, simAccess, teleportFlags);
            return true;
        }

        internal static byte[] TeleportCancel(Guid agent, Guid session)
        {
            return AgentBody(agent, session, 0);
        }
    }

    /// <summary>Region handle plus the simulator's network endpoint.</summary>
    internal readonly record struct SimulatorEndpoint(ulong RegionHandle, IPEndPoint EndPoint);

    internal readonly record struct SimCrossedRegion(Guid AgentId, Guid SessionId, SimulatorEndpoint Simulator, string SeedCapability, Vector3 Position, Vector3 LookAt);

    internal readonly record struct SimTeleportFinish(Guid AgentId, uint LocationId, SimulatorEndpoint Simulator, string SeedCapability, byte SimAccess, uint TeleportFlags);

    /// <summary>
    /// EstablishAgentCommunication: the child region's agent-specific seed and the simulator endpoint it belongs to.
    /// The region handle is not part of this message; the viewer matches it against the neighbour it announced.
    /// </summary>
    internal readonly record struct SimEstablishAgentCommunication(Guid AgentId, Uri SeedCapability, IPEndPoint EndPoint);
}
