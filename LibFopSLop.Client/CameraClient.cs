using System.Numerics;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>One script-driven camera parameter, mirroring the LSL CAMERA_* constants.</summary>
    public sealed record CameraProperty(int Type, float Value);

    public sealed record CameraFollowPropertiesEvent(Guid SourceId, IReadOnlyList<CameraProperty> Properties) : ClientEvent;

    public sealed record CameraFollowClearedEvent(Guid SourceId) : ClientEvent;

    /// <summary>The viewer's active follow-camera source changed; null means no scripted camera remains.</summary>
    public sealed record CameraFollowActiveEvent(Guid? SourceId) : ClientEvent;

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

        /// <summary>Latest merged follow-camera parameters per source object.</summary>
        public IReadOnlyList<(Guid SourceId, IReadOnlyList<CameraProperty> Properties)> FollowedObjects => _client.GetConnectedSession().FollowCameraSources;

        /// <summary>The source whose Active row is on top of the viewer's follow-camera stack, or null.</summary>
        public Guid? ActiveSource => _client.GetConnectedSession().ActiveCameraSource;

        /// <summary>
        /// Takes the camera away from a source whose object is gone, as if its script had said so. The next source on the
        /// stack follows; a <see cref="CameraFollowActiveEvent"/> tells which (LLFollowCamMgr::removeFollowCamParams, called
        /// from LLViewerObject::markDead, llviewerobject.cpp:522-525).
        /// </summary>
        public void ReleaseSource(Guid sourceId) => _client.GetConnectedSession().ReleaseCameraSource(sourceId);

        /// <summary>Latest script-driven camera collision plane, or null before one arrives.</summary>
        public Vector4? ConstraintPlane => _client.GetConnectedSession().CameraConstraintPlane;

        /// <summary>
        /// Avatar-relative camera centre reported in AgentUpdate.CameraCenter. The viewer sends its real
        /// third-person camera here; a headless caller defaults to the avatar position (zero). The simulator
        /// uses it for camera-collision constraints (CameraConstraint) and spatial priority.
        /// </summary>
        public Vector3 CenterOffset
        {
            get => _client.GetConnectedSession().CameraCenterOffset;
            set => _client.GetConnectedSession().CameraCenterOffset = value;
        }
    }

    internal sealed partial class ClientSession
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, IReadOnlyList<CameraProperty>> _followCameras = new();
        private readonly Lock _cameraGate = new();
        private readonly List<Guid> _activeCameraSources = [];
        private Vector4? _cameraConstraintPlane;

        internal IReadOnlyList<(Guid SourceId, IReadOnlyList<CameraProperty> Properties)> FollowCameraSources =>
            _followCameras.Select(entry => (entry.Key, entry.Value)).ToArray();

        internal Guid? ActiveCameraSource
        {
            get
            {
                lock (_cameraGate)
                {
                    return _activeCameraSources.Count == 0 ? null : _activeCameraSources[^1];
                }
            }
        }

        internal Vector4? CameraConstraintPlane => _cameraConstraintPlane;

        private sealed record CameraCenterState(Vector3 Offset);

        private volatile CameraCenterState _cameraCenter = new(Vector3.Zero);

        /// <summary>The avatar-relative AgentUpdate camera centre, read by the movement tick.</summary>
        internal Vector3 CameraCenterOffset
        {
            get => _cameraCenter.Offset;
            set
            {
                if (float.IsFinite(value.X) == false || float.IsFinite(value.Y) == false || float.IsFinite(value.Z) == false)
                {
                    throw new ArgumentOutOfRangeException(nameof(value), "The camera centre offset must be finite.");
                }

                _cameraCenter = new CameraCenterState(value);
            }
        }

        private static bool IsFollowCameraPropertyType(int type)
        {
            return type is >= CameraPropertyType.Pitch and <= CameraPropertyType.FocusLocked;
        }

        private void ObserveCameraProperties(Packet packet)
        {
            switch (packet.Message)
            {
                case MessageId.SetFollowCamProperties:
                    if (SimMessages.TryReadFollowCamProperties(packet.Body, out var sourceId, out var properties) == false)
                    {
                        return;
                    }

                    ObserveFollowCameraProperties(sourceId, properties);
                    break;
                case MessageId.ClearFollowCamProperties:
                    if (SimMessages.TryReadClearFollowCamProperties(packet.Body, out var cleared) == false)
                    {
                        return;
                    }

                    _followCameras.TryRemove(cleared, out _);
                    var activeAfterClear = RemoveActiveCameraSource(cleared);
                    _events.TryWrite(new CameraFollowClearedEvent(cleared));
                    if (activeAfterClear is null)
                    {
                        _events.TryWrite(new CameraFollowActiveEvent(null));
                    }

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

        private void ObserveFollowCameraProperties(Guid sourceId, IReadOnlyList<SimCameraProperty> properties)
        {
            var known = properties.Where(row => IsFollowCameraPropertyType(row.Type)).ToArray();
            if (known.Length == 0)
            {
                return;
            }

            var rows = _followCameras.TryGetValue(sourceId, out var existing) == true
                ? existing.ToList()
                : [];
            var changed = false;
            var touchedPosition = false;
            var touchedFocus = false;
            var touchedFocusOffset = false;
            foreach (var row in known)
            {
                var index = rows.FindIndex(item => item.Type == row.Type);
                if (index >= 0)
                {
                    rows[index] = new CameraProperty(row.Type, row.Value);
                }
                else
                {
                    rows.Add(new CameraProperty(row.Type, row.Value));
                }

                changed = true;
                switch (row.Type)
                {
                    case CameraPropertyType.PositionX or CameraPropertyType.PositionY or CameraPropertyType.PositionZ:
                        touchedPosition = true;
                        break;
                    case CameraPropertyType.FocusX or CameraPropertyType.FocusY or CameraPropertyType.FocusZ:
                        touchedFocus = true;
                        break;
                    case CameraPropertyType.FocusOffsetX or CameraPropertyType.FocusOffsetY or CameraPropertyType.FocusOffsetZ:
                        touchedFocusOffset = true;
                        break;
                    case CameraPropertyType.Active:
                        SetCameraActive(sourceId, row.Value != 0);
                        break;
                }
            }

            // The viewer builds each vector fresh per message from the components present and leaves the rest zero
            // (process_set_follow_cam_properties, llviewermessage.cpp:4282-4389), replacing the whole vector.
            ZeroMissingVectorComponents(rows, known, touchedPosition, CameraPropertyType.PositionX);
            ZeroMissingVectorComponents(rows, known, touchedFocus, CameraPropertyType.FocusX);
            ZeroMissingVectorComponents(rows, known, touchedFocusOffset, CameraPropertyType.FocusOffsetX);

            if (changed == false)
            {
                return;
            }

            var merged = Array.AsReadOnly(rows.ToArray());
            _followCameras[sourceId] = merged;
            _events.TryWrite(new CameraFollowPropertiesEvent(sourceId, merged));
        }

        private static void ZeroMissingVectorComponents(List<CameraProperty> rows, SimCameraProperty[] packet, bool touched, int firstType)
        {
            if (touched == false)
            {
                return;
            }

            for (var type = firstType; type < firstType + 3; type++)
            {
                if (packet.Any(item => item.Type == type))
                {
                    continue;
                }

                var index = rows.FindIndex(item => item.Type == type);
                if (index >= 0)
                {
                    rows[index] = new CameraProperty(type, 0);
                }
                else
                {
                    rows.Add(new CameraProperty(type, 0));
                }
            }
        }

        private void SetCameraActive(Guid sourceId, bool active)
        {
            Guid? previous;
            lock (_cameraGate)
            {
                previous = _activeCameraSources.Count == 0 ? null : _activeCameraSources[^1];
                _activeCameraSources.Remove(sourceId);
                if (active == true)
                {
                    _activeCameraSources.Add(sourceId);
                }
            }

            var current = ActiveCameraSource;
            if (current != previous)
            {
                _events.TryWrite(new CameraFollowActiveEvent(current));
            }
        }

        internal void ReleaseCameraSource(Guid sourceId)
        {
            _followCameras.TryRemove(sourceId, out _);
            SetCameraActive(sourceId, active: false);
        }

        private Guid? RemoveActiveCameraSource(Guid sourceId)
        {
            lock (_cameraGate)
            {
                _activeCameraSources.Remove(sourceId);
                return _activeCameraSources.Count == 0 ? null : _activeCameraSources[^1];
            }
        }
    }
}
