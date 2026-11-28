using System.Numerics;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>One script-driven camera parameter, mirroring the LSL CAMERA_* constants.</summary>
    public sealed record CameraProperty(int Type, float Value);

    public sealed record CameraFollowPropertiesEvent(Guid SourceId, IReadOnlyList<CameraProperty> Properties) : ClientEvent;

    public sealed record CameraFollowClearedEvent(Guid SourceId) : ClientEvent;

    /// <summary>The simulator's camera collision plane (xyz normal plus distance in w).</summary>
    public sealed record CameraConstraintEvent(Vector4 Plane) : ClientEvent;

    /// <summary>
    /// The <c>SetFollowCamProperties</c> wire ids (the viewer's <c>EFollowCamAttributes</c>).
    /// The simulator translates the LSL <c>CAMERA_*</c> ids into these values; they are not the LSL ids.
    /// Positions and offsets use three consecutive ids.
    /// </summary>
    public static class CameraPropertyType
    {
        public const int Pitch = 0;
        public const int FocusOffset = 1;
        public const int FocusOffsetX = 2;
        public const int FocusOffsetY = 3;
        public const int FocusOffsetZ = 4;
        public const int PositionLag = 5;
        public const int FocusLag = 6;
        public const int Distance = 7;
        public const int BehindnessAngle = 8;
        public const int BehindnessLag = 9;
        public const int PositionThreshold = 10;
        public const int FocusThreshold = 11;
        public const int Active = 12;
        public const int Position = 13;
        public const int PositionX = 14;
        public const int PositionY = 15;
        public const int PositionZ = 16;
        public const int Focus = 17;
        public const int FocusX = 18;
        public const int FocusY = 19;
        public const int FocusZ = 20;
        public const int PositionLocked = 21;
        public const int FocusLocked = 22;
    }

    public sealed class CameraClient
    {
        private readonly SecondLifeClient _client;

        internal CameraClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>Latest follow-camera parameters per source object.</summary>
        public IReadOnlyList<(Guid SourceId, IReadOnlyList<CameraProperty> Properties)> FollowedObjects => _client.GetConnectedSession().FollowCameraSources;

        /// <summary>Latest script-driven camera collision plane, or null before one arrives.</summary>
        public Vector4? ConstraintPlane => _client.GetConnectedSession().CameraConstraintPlane;
    }

    internal sealed partial class ClientSession
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, IReadOnlyList<CameraProperty>> _followCameras = new();
        private Vector4? _cameraConstraintPlane;

        internal IReadOnlyList<(Guid SourceId, IReadOnlyList<CameraProperty> Properties)> FollowCameraSources =>
            _followCameras.Select(entry => (entry.Key, entry.Value)).ToArray();

        internal Vector4? CameraConstraintPlane => _cameraConstraintPlane;

        private void ObserveCameraProperties(Packet packet)
        {
            switch (packet.Message)
            {
                case MessageId.SetFollowCamProperties:
                    if (SimMessages.TryReadFollowCamProperties(packet.Body, out var sourceId, out var properties) == false)
                    {
                        return;
                    }

                    var rows = properties.Select(row => new CameraProperty(row.Type, row.Value)).ToArray();
                    _followCameras[sourceId] = rows;
                    _events.TryWrite(new CameraFollowPropertiesEvent(sourceId, Array.AsReadOnly(rows)));
                    break;
                case MessageId.ClearFollowCamProperties:
                    if (SimMessages.TryReadClearFollowCamProperties(packet.Body, out var cleared) == false)
                    {
                        return;
                    }

                    _followCameras.TryRemove(cleared, out _);
                    _events.TryWrite(new CameraFollowClearedEvent(cleared));
                    break;
                case MessageId.CameraConstraint:
                    if (SimMessages.TryReadCameraConstraint(packet.Body, out var plane) == false)
                    {
                        return;
                    }

                    _cameraConstraintPlane = plane;
                    _events.TryWrite(new CameraConstraintEvent(plane));
                    break;
            }
        }
    }
}
