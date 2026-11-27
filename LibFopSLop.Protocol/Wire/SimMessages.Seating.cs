using System.Numerics;

namespace LibFopSLop.Protocol.Wire
{
    public sealed record SimSitResponse(
        Guid ObjectId,
        bool AutoPilot,
        Vector3 Position,
        Quaternion Rotation,
        Vector3 CameraEye,
        Vector3 CameraAt,
        bool ForceMouselook);

    public static partial class SimMessages
    {
        internal static byte[] RequestSit(Guid agent, Guid session, Guid objectId, Vector3 offset)
        {
            var body = AgentBody(agent, session, GuidSize + VectorSize);
            var writer = new FieldWriter(body.AsSpan(AgentDataSize));
            writer.Guid(objectId);
            writer.Vector(offset);
            return body;
        }

        internal static byte[] Sit(Guid agent, Guid session)
        {
            return AgentBody(agent, session, 0);
        }

        public static bool TryReadSitResponse(ReadOnlySpan<byte> body, out SimSitResponse response)
        {
            response = null!;
            var reader = new FieldReader(body);
            if (reader.TryGuid(out var objectId) == false || objectId == Guid.Empty
                || reader.TryBool(out var autoPilot) == false
                || reader.TryVector(out var position) == false || IsFinitePosition(position) == false
                || reader.TryQuaternion(out var rotation) == false
                || reader.TryVector(out var cameraEye) == false || IsFinitePosition(cameraEye) == false
                || reader.TryVector(out var cameraAt) == false || IsFinitePosition(cameraAt) == false
                || reader.TryBool(out var forceMouselook) == false || reader.AtEnd == false)
            {
                return false;
            }

            response = new SimSitResponse(objectId, autoPilot, position, rotation, cameraEye, cameraAt, forceMouselook);
            return true;
        }
    }
}
