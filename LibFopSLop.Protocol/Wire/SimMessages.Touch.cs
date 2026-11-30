using System.Numerics;

namespace LibFopSLop.Protocol.Wire
{
    /// <summary>
    /// One SurfaceInfo row as the viewer packs it from LLPickInfo (lltoolgrab.cpp:1183-1190). UVCoord and STCoord
    /// are the texture and surface coordinates, FaceIndex is the picked face, and the remaining vectors are in region
    /// space. The viewer fills these from its renderer pick; a headless caller supplies its own pick or leaves them
    /// at <see cref="Unknown"/>, which is the viewer's no-intersection state.
    /// </summary>
    public readonly record struct TouchSurfaceInfo(
        Vector3 UvCoord,
        Vector3 StCoord,
        int FaceIndex,
        Vector3 Position,
        Vector3 Normal,
        Vector3 Binormal)
    {
        /// <summary>The viewer's uninitialized pick: UV/ST (-1,-1,0), face -1 and zero vectors.</summary>
        public static TouchSurfaceInfo Unknown { get; } = new(new Vector3(-1, -1, 0), new Vector3(-1, -1, 0), -1,
            Vector3.Zero, Vector3.Zero, Vector3.Zero);
    }

    public static partial class SimMessages
    {
        private const int TouchSurfaceSize = 5 * VectorSize + sizeof(int);

        internal static byte[] ObjectGrab(Guid agent, Guid session, uint localId, Vector3? grabOffset = null,
            TouchSurfaceInfo? surface = null)
        {
            var body = AgentBody(agent, session, sizeof(uint) + VectorSize + sizeof(byte) + TouchSurfaceSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt32(localId);
            // A menu touch sends zero; the grab tool sends the root-to-picked-part offset in the root's frame.
            writer.Vector(grabOffset ?? Vector3.Zero);
            WriteTouchSurface(ref writer, surface);
            return body;
        }

        internal static byte[] ObjectDeGrab(Guid agent, Guid session, uint localId, TouchSurfaceInfo? surface = null)
        {
            var body = AgentBody(agent, session, sizeof(uint) + sizeof(byte) + TouchSurfaceSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.UInt32(localId);
            WriteTouchSurface(ref writer, surface);
            return body;
        }

        internal static byte[] ObjectGrabUpdate(Guid agent, Guid session, Guid objectId, Vector3 grabOffsetInitial, Vector3 grabPosition,
            uint timeSinceLast, TouchSurfaceInfo? surface = null)
        {
            var body = AgentBody(agent, session, GuidSize + 2 * VectorSize + sizeof(uint) + sizeof(byte) + TouchSurfaceSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(objectId);
            writer.Vector(grabOffsetInitial);
            writer.Vector(grabPosition);
            writer.UInt32(timeSinceLast);
            WriteTouchSurface(ref writer, surface);
            return body;
        }

        private static void WriteTouchSurface(ref FieldWriter writer, TouchSurfaceInfo? surface)
        {
            const byte SurfaceCount = 1;
            var value = surface ?? TouchSurfaceInfo.Unknown;
            writer.BlockCount(SurfaceCount);
            writer.Vector(value.UvCoord);
            writer.Vector(value.StCoord);
            writer.Int32(value.FaceIndex);
            writer.Vector(value.Position);
            writer.Vector(value.Normal);
            writer.Vector(value.Binormal);
        }
    }
}
