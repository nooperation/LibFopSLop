using System.Numerics;

namespace LibFopSLop.Protocol.Wire
{
    public static partial class SimMessages
    {
        /// <summary>RequestPayPrice has only the ObjectData block; the viewer sends it reliable and unencoded.</summary>
        internal static byte[] RequestPayPrice(Guid objectId)
        {
            var body = new byte[GuidSize];
            WriteGuid(body, objectId);
            return body;
        }

        internal static bool TryReadPayPriceReply(ReadOnlySpan<byte> body, out Guid objectId, out int defaultPayPrice,
            out IReadOnlyList<int> payButtons)
        {
            objectId = default;
            defaultPayPrice = 0;
            payButtons = Array.Empty<int>();
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var readObject) == false
                || reader.TryInt32(out var readDefault) == false
                || reader.TryBlockCount(out var buttonCount) == false)
            {
                return false;
            }

            var buttons = new int[buttonCount];
            for (var index = 0; index < buttonCount; index++)
            {
                if (reader.TryInt32(out var button) == false)
                {
                    return false;
                }

                buttons[index] = button;
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            objectId = readObject;
            defaultPayPrice = readDefault;
            payButtons = Array.AsReadOnly(buttons);
            return true;
        }

        internal static byte[] ObjectSpinStart(Guid agent, Guid session, Guid objectId)
        {
            return AgentObjectBody(agent, session, objectId, 0);
        }

        internal static byte[] ObjectSpinStop(Guid agent, Guid session, Guid objectId)
        {
            return AgentObjectBody(agent, session, objectId, 0);
        }

        internal static byte[] ObjectSpinUpdate(Guid agent, Guid session, Guid objectId, Quaternion rotation)
        {
            var body = AgentObjectBody(agent, session, objectId, VectorSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize + GuidSize));
            writer.Quaternion(rotation);
            return body;
        }

        private static byte[] AgentObjectBody(Guid agent, Guid session, Guid objectId, int extraBytes)
        {
            var body = AgentBody(agent, session, GuidSize + extraBytes);
            WriteGuid(body.AsSpan(AgentDataSize), objectId);
            return body;
        }

        /// <summary>Reads SetFollowCamProperties: the camera source object and its typed property rows.</summary>
        internal static bool TryReadFollowCamProperties(ReadOnlySpan<byte> body, out Guid objectId,
            out IReadOnlyList<SimCameraProperty> properties)
        {
            objectId = default;
            properties = Array.Empty<SimCameraProperty>();
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var readObject) == false || reader.TryBlockCount(out var count) == false)
            {
                return false;
            }

            var rows = new SimCameraProperty[count];
            for (var index = 0; index < count; index++)
            {
                if (reader.TryInt32(out var type) == false || reader.TryFloat32(out var value) == false)
                {
                    return false;
                }

                rows[index] = new SimCameraProperty(type, value);
            }

            if (reader.AtEnd == false)
            {
                return false;
            }

            objectId = readObject;
            properties = Array.AsReadOnly(rows);
            return true;
        }

        internal static bool TryReadClearFollowCamProperties(ReadOnlySpan<byte> body, out Guid objectId)
        {
            objectId = default;
            if (body.Length != GuidSize)
            {
                return false;
            }

            objectId = ReadGuid(body);
            return true;
        }

        internal static bool TryReadCameraConstraint(ReadOnlySpan<byte> body, out Vector4 plane)
        {
            plane = default;
            var reader = new FieldReader(body);
            if (reader.TryFloat32(out var x) == false
                || reader.TryFloat32(out var y) == false
                || reader.TryFloat32(out var z) == false
                || reader.TryFloat32(out var w) == false
                || reader.AtEnd == false)
            {
                return false;
            }

            plane = new Vector4(x, y, z, w);
            return true;
        }
    }

    internal readonly record struct SimCameraProperty(int Type, float Value);
}
