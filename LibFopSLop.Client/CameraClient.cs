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

    /// <summary>LSL CAMERA_* parameter ids; positions and offsets use three consecutive ids.</summary>
    public static class CameraPropertyType
    {
        public const int Active = 0;
        public const int BehindnessAngle = 1;
        public const int BehindnessLag = 2;
        public const int Position = 3;
        public const int Focus = 6;
        public const int FocusOffset = 9;
        public const int PositionThreshold = 12;
        public const int FocusThreshold = 13;
        public const int PositionLag = 14;
        public const int FocusLag = 15;
        public const int Distance = 16;
        public const int PositionLockOffset = 17;
        public const int FocusLockOffset = 20;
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
