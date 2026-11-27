using System.Numerics;

namespace LibFopSLop.Protocol.Wire
{
    /// <summary>TeleportProgress (server to viewer): the current stage text plus the teleport flags.</summary>
    public sealed record SimTeleportProgress(Guid AgentId, uint Flags, string Message);

    /// <summary>
    /// ScriptTeleportRequest (server to viewer) from <c>llMapDestination</c>/<c>llTeleportAgent</c>. The viewer only opens
    /// the map with a beacon; it never teleports by itself.
    /// </summary>
    public sealed record SimScriptTeleportRequest(string ObjectName, string SimName, Vector3 Position, Vector3 LookAt, uint Flags);

    public static partial class SimMessages
    {
        /// <summary>TeleportLandmarkRequest: the viewer sends this when a landmark is used; the template marks it Zerocoded.</summary>
        internal static byte[] TeleportByLandmark(Guid agent, Guid session, Guid landmarkId)
        {
            var body = AgentBody(agent, session, GuidSize);
            WriteGuid(body.AsSpan(AgentDataSize), landmarkId);
            return body;
        }

        /// <summary>TeleportLureRequest: TeleportFlags is a legacy field the simulator now derives itself.</summary>
        internal static byte[] TeleportByLure(Guid agent, Guid session, Guid lureId, uint teleportFlags)
        {
            var body = AgentBody(agent, session, GuidSize + sizeof(uint));
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(lureId);
            writer.UInt32(teleportFlags);
            return body;
        }

        /// <summary>
        /// TeleportRequest: the destination is named by region UUID instead of region handle. The template defines it, but no
        /// viewer send path exists in the checkout, so treat it as an unconfirmed alternative to TeleportLocationRequest.
        /// </summary>
        internal static byte[] TeleportByRegionId(Guid agent, Guid session, Guid regionId, Vector3 position, Vector3 lookAt)
        {
            var body = AgentBody(agent, session, GuidSize + 2 * VectorSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(regionId);
            writer.Vector(position);
            writer.Vector(lookAt);
            return body;
        }

        internal static bool TryReadTeleportProgress(ReadOnlySpan<byte> body, out SimTeleportProgress progress)
        {
            progress = null!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var agent) == false
                || reader.TryUInt32(out var flags) == false
                || reader.TryString8(out var message) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            progress = new SimTeleportProgress(agent, flags, message);
            return true;
        }

        internal static bool TryReadScriptTeleportRequest(ReadOnlySpan<byte> body, out SimScriptTeleportRequest request)
        {
            request = null!;
            var reader = new FieldReader(body);
            if (reader.TryString8(out var objectName) == false
                || reader.TryString8(out var simName) == false
                || reader.TryVector(out var position) == false
                || reader.TryVector(out var lookAt) == false)
            {
                return false;
            }

            // The Options block is optional; when present it is a variable block of one Flags row per entry.
            const uint DefaultBeaconFlags = 1 | 2;
            var flags = DefaultBeaconFlags;
            if (reader.AtEnd == false)
            {
                if (reader.TryBlockCount(out var optionCount) == false || optionCount == 0)
                {
                    return false;
                }

                for (var index = 0; index < optionCount; index++)
                {
                    if (reader.TryUInt32(out var optionFlags) == false)
                    {
                        return false;
                    }

                    flags = optionFlags;
                }
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            request = new SimScriptTeleportRequest(objectName, simName, position, lookAt, flags);
            return true;
        }
    }
}
