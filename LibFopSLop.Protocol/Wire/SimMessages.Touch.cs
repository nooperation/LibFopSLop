using System.Numerics;

namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        private const int TouchSurfaceSize = 5 * VectorSize + sizeof(int);

        internal static byte[] ObjectGrab(Guid agent, Guid session, uint localId, Vector3? grabOffset = null)
        {
            var body = AgentBody(agent, session, sizeof(uint) + VectorSize + sizeof(byte) + TouchSurfaceSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt32(localId);
            // A menu touch sends zero; the grab tool sends the root-to-picked-part offset in the root's frame.
            writer.Vector(grabOffset ?? Vector3.Zero);
            WriteUnknownTouchSurface(ref writer);
            return body;
        }

        internal static byte[] ObjectDeGrab(Guid agent, Guid session, uint localId)
        {
            var body = AgentBody(agent, session, sizeof(uint) + sizeof(byte) + TouchSurfaceSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt32(localId);
            WriteUnknownTouchSurface(ref writer);
            return body;
        }

        internal static byte[] ObjectGrabUpdate(Guid agent, Guid session, Guid objectId, Vector3 grabOffsetInitial, Vector3 grabPosition, uint timeSinceLast)
        {
            var body = AgentBody(agent, session, GuidSize + 2 * VectorSize + sizeof(uint) + sizeof(byte) + TouchSurfaceSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(objectId);
            writer.Vector(grabOffsetInitial);
            writer.Vector(grabPosition);
            writer.UInt32(timeSinceLast);
            WriteUnknownTouchSurface(ref writer);
            return body;
        }

        private static void WriteUnknownTouchSurface(ref FieldWriter writer)
        {
            const byte SurfaceCount = 1;
            const int UnknownFaceIndex = -1;
            var unknownCoordinates = new Vector3(-1, -1, 0);
            writer.BlockCount(SurfaceCount);
            writer.Vector(unknownCoordinates);
            writer.Vector(unknownCoordinates);
            writer.Int32(UnknownFaceIndex);
            writer.Vector(Vector3.Zero); // No viewer pick intersection.
            writer.Vector(Vector3.Zero); // No surface normal.
            writer.Vector(Vector3.Zero); // No surface binormal.
        }
    }
}
