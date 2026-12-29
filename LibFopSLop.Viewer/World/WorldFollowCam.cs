using System.Numerics;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.World
{
    /// <summary>
    /// One scripted camera's parameters (LLFollowCamParams, llfollowcam.cpp:105-220), built from the merged
    /// SetFollowCamProperties rows of the active source. Values are clamped exactly as the official setters clamp them.
    /// Position and focus are region coordinates; <see cref="WorldFollowCam.CopyParams"/> moves them into the render frame.
    /// </summary>
    public sealed record WorldFollowCamParams
    {
        public const float MinimumDistance = 0.5f;
        public const float ParamsMaximumDistance = 1000f;

        public float PositionLag { get; init; } = 0.1f;
        public float FocusLag { get; init; } = 0.1f;
        public float PositionThreshold { get; init; } = 1f;
        public float FocusThreshold { get; init; } = 1f;
        public float Distance { get; init; } = 3f;
        public float Pitch { get; init; }
        public Vector3 FocusOffset { get; init; } = new(1f, 0f, 0f);
        public float BehindnessAngle { get; init; } = 10f;
        public float BehindnessLag { get; init; }
        public bool PositionLocked { get; init; }
        public bool FocusLocked { get; init; }
        public Vector3? Position { get; init; }
        public Vector3? Focus { get; init; }

        /// <summary>Applies the rows the way process_set_follow_cam_properties does (llviewermessage.cpp:4277-4390).</summary>
        public static WorldFollowCamParams FromProperties(IReadOnlyList<CameraProperty> properties)
        {
            ArgumentNullException.ThrowIfNull(properties);
            var result = new WorldFollowCamParams();
            Vector3? position = null;
            Vector3? focus = null;
            Vector3? focusOffset = null;
            foreach (var property in properties)
            {
                var value = property.Value;
                if (float.IsFinite(value) == false)
                {
                    continue;
                }

                switch (property.Type)
                {
                    case CameraPropertyType.Pitch:
                        result = result with { Pitch = Math.Clamp(value, -45f, 80f) };
                        break;
                    case CameraPropertyType.FocusOffsetX:
                        focusOffset = (focusOffset ?? Vector3.Zero) with { X = value };
                        break;
                    case CameraPropertyType.FocusOffsetY:
                        focusOffset = (focusOffset ?? Vector3.Zero) with { Y = value };
                        break;
                    case CameraPropertyType.FocusOffsetZ:
                        focusOffset = (focusOffset ?? Vector3.Zero) with { Z = value };
                        break;
                    case CameraPropertyType.PositionLag:
                        result = result with { PositionLag = Math.Clamp(value, 0f, 3f) };
                        break;
                    case CameraPropertyType.FocusLag:
                        result = result with { FocusLag = Math.Clamp(value, 0f, 3f) };
                        break;
                    case CameraPropertyType.Distance:
                        result = result with { Distance = Math.Clamp(value, MinimumDistance, ParamsMaximumDistance) };
                        break;
                    case CameraPropertyType.BehindnessAngle:
                        result = result with { BehindnessAngle = Math.Clamp(value, 0f, 180f) };
                        break;
                    case CameraPropertyType.BehindnessLag:
                        result = result with { BehindnessLag = Math.Clamp(value, 0f, 3f) };
                        break;
                    case CameraPropertyType.PositionThreshold:
                        result = result with { PositionThreshold = Math.Clamp(value, 0f, 4f) };
                        break;
                    case CameraPropertyType.FocusThreshold:
                        result = result with { FocusThreshold = Math.Clamp(value, 0f, 4f) };
                        break;
                    case CameraPropertyType.PositionX:
                        position = (position ?? Vector3.Zero) with { X = value };
                        break;
                    case CameraPropertyType.PositionY:
                        position = (position ?? Vector3.Zero) with { Y = value };
                        break;
                    case CameraPropertyType.PositionZ:
                        position = (position ?? Vector3.Zero) with { Z = value };
                        break;
                    case CameraPropertyType.FocusX:
                        focus = (focus ?? Vector3.Zero) with { X = value };
                        break;
                    case CameraPropertyType.FocusY:
                        focus = (focus ?? Vector3.Zero) with { Y = value };
                        break;
                    case CameraPropertyType.FocusZ:
                        focus = (focus ?? Vector3.Zero) with { Z = value };
                        break;
                    case CameraPropertyType.PositionLocked:
                        result = result with { PositionLocked = value != 0f };
                        break;
                    case CameraPropertyType.FocusLocked:
                        result = result with { FocusLocked = value != 0f };
                        break;
                }
            }

            if (focusOffset is { } offset)
            {
                // LLFollowCamParams::setFocusOffset clamps each component to [-10, 10].
                result = result with { FocusOffset = Vector3.Clamp(offset, new Vector3(-10f), new Vector3(10f)) };
            }

            return result with { Position = position, Focus = focus };
        }
    }

    /// <summary>
    /// LLFollowCam (llfollowcam.cpp:250-640): the scripted camera that trails a subject with position and focus lag,
    /// thresholds, a pitch, a distance and a behindness constraint. Positions are in the render frame. The simulated
    /// eye and focus are kept relative to the subject so <see cref="Pose"/> follows the avatar exactly between steps.
    /// Allocation-free per step.
    /// </summary>
    public sealed class WorldFollowCam
    {
        // MAX_CAMERA_DISTANCE_FROM_AGENT (llagentcamera.cpp:78), set on the agent camera's follow cam (:192).
        public const float MaximumDistanceFromSubject = 50f;
        private const float ZoomFactor = 0.1f;
        private const float MinimumZoomAmount = 0.1f;
        private const float DistanceEpsilon = 0.0001f;
        private const float BehindnessEpsilon = 1f;
        private const float RelativeHalfLife = 0.05f;

        private float _positionLag = 0.1f;
        private float _focusLag = 0.1f;
        private float _positionThreshold = 1f;
        private float _focusThreshold = 1f;
        private float _distance = 3f;
        private float _pitch;
        private float _pitchCos = 1f;
        private float _pitchSin;
        private Vector3 _focusOffset = new(1f, 0f, 0f);
        private float _behindnessAngle = 10f;
        private float _behindnessLag;
        private bool _positionLocked;
        private bool _focusLocked;
        private Vector3 _position;
        private Vector3 _focus;
        private Vector3 _subjectPosition;
        private Quaternion _subjectRotation = Quaternion.Identity;
        private Vector3 _simulatedPosition;
        private Vector3 _simulatedFocus;
        private Vector3 _relativePosition;
        private Vector3 _relativeFocus;
        private float _simulatedDistance = 3f;

        public bool PositionLocked => _positionLocked;

        public bool ZoomedToMinimumDistance { get; private set; }

        public float SimulatedDistance => _simulatedDistance;

        /// <summary>LLSmoothInterpolation::getInterpolant (llcriticaldamp.cpp:84-120): 1 - 2^(-dt / lag), 1 for no lag.</summary>
        public static float Interpolant(float timeConstant, float deltaSeconds) =>
            timeConstant == 0f ? 1f : Math.Clamp(1f - MathF.Pow(2f, -deltaSeconds / timeConstant), 0f, 1f);

        /// <summary>changeCameraToFollow's "bang-in" (llagentcamera.cpp:2400-2405): start from the current camera.</summary>
        public void Reset(Vector3 eye, Vector3 focus, Vector3 subjectPosition, Quaternion subjectRotation)
        {
            _subjectPosition = subjectPosition;
            _subjectRotation = subjectRotation;
            _position = eye;
            _focus = focus;
            _simulatedPosition = eye;
            _simulatedFocus = focus;
            var inverse = Quaternion.Conjugate(subjectRotation);
            _relativePosition = Vector3.Transform(eye - subjectPosition, inverse);
            _relativeFocus = Vector3.Transform(focus - subjectPosition, inverse);
        }

        /// <summary>Moves the simulated points with the render frame (region crossings re-base it).</summary>
        public void Shift(Vector3 delta)
        {
            _position += delta;
            _focus += delta;
            _simulatedPosition += delta;
            _simulatedFocus += delta;
            _subjectPosition += delta;
        }

        /// <summary>
        /// LLFollowCam::copyParams (llfollowcam.cpp:265-290). Setters that only act on change (distance, position, focus)
        /// keep that behaviour, so a user zoom lasts until the script sends a new distance. <paramref name="frameOffset"/>
        /// moves the script's region coordinates into the render frame.
        /// </summary>
        public void CopyParams(WorldFollowCamParams parameters, Vector3 frameOffset)
        {
            _positionLag = parameters.PositionLag;
            _focusLag = parameters.FocusLag;
            _focusThreshold = parameters.FocusThreshold;
            _positionThreshold = parameters.PositionThreshold;
            if (_pitch != parameters.Pitch)
            {
                _pitch = parameters.Pitch;
                var radians = _pitch * (MathF.PI / 180f);
                _pitchCos = MathF.Cos(radians);
                _pitchSin = MathF.Sin(radians);
            }

            _focusOffset = parameters.FocusOffset;
            _behindnessAngle = parameters.BehindnessAngle;
            _behindnessLag = parameters.BehindnessLag;
            var inverse = Quaternion.Conjugate(_subjectRotation);
            _positionLocked = parameters.PositionLocked;
            if (_positionLocked)
            {
                _relativePosition = Vector3.Transform(_simulatedPosition - _subjectPosition, inverse);
            }

            _focusLocked = parameters.FocusLocked;
            if (_focusLocked)
            {
                _relativeFocus = Vector3.Transform(_simulatedFocus - _subjectPosition, inverse);
            }

            var distance = Math.Clamp(parameters.Distance, WorldFollowCamParams.MinimumDistance, MaximumDistanceFromSubject);
            if (distance != _distance)
            {
                _distance = distance;
                _simulatedDistance = distance;
                ZoomedToMinimumDistance = false;
            }

            if (parameters.Position is { } position && position + frameOffset != _position)
            {
                _position = position + frameOffset;
                _simulatedPosition = _position;
                if (_positionLocked)
                {
                    _relativePosition = Vector3.Transform(_position - _subjectPosition, inverse);
                }
            }

            if (parameters.Focus is { } focus && focus + frameOffset != _focus)
            {
                _focus = focus + frameOffset;
                _simulatedFocus = _focus;
                if (_focusLocked)
                {
                    _relativeFocus = Vector3.Transform(_focus - _subjectPosition, inverse);
                }
            }
        }

        public void SetSubject(Vector3 position, Quaternion rotation)
        {
            _subjectPosition = position;
            _subjectRotation = rotation;
        }

        /// <summary>LLFollowCam::update (llfollowcam.cpp:293-447) for one frame of <paramref name="deltaSeconds"/>.</summary>
        public void Update(float deltaSeconds)
        {
            var inverse = Quaternion.Conjugate(_subjectRotation);
            var offsetSubjectPosition = _subjectPosition + Vector3.Transform(_focusOffset, _subjectRotation);
            var simulatedPosition = _simulatedPosition;
            var vectorFromCameraToSubject = offsetSubjectPosition - simulatedPosition;
            var relativeLerp = Interpolant(RelativeHalfLife, deltaSeconds);

            var focusPoint = _simulatedFocus;
            if (_focusLocked)
            {
                _relativeFocus = Vector3.Transform(focusPoint - _subjectPosition, inverse);
            }
            else
            {
                var focusOffset = offsetSubjectPosition - focusPoint;
                var focusOffsetDistance = focusOffset.Length();
                if (focusOffsetDistance > _focusThreshold && focusOffsetDistance > 0f)
                {
                    var wanted = focusPoint + focusOffset / focusOffsetDistance * (focusOffsetDistance - _focusThreshold);
                    focusPoint = Vector3.Lerp(focusPoint, wanted, Interpolant(_focusLag, deltaSeconds));
                    _simulatedFocus = focusPoint;
                }

                _relativeFocus = Vector3.Lerp(_relativeFocus, Vector3.Transform(focusPoint - _subjectPosition, inverse), relativeLerp);
            }

            if (_positionLocked)
            {
                _relativePosition = Vector3.Transform(simulatedPosition - _subjectPosition, inverse);
                return;
            }

            var horizontal = vectorFromCameraToSubject with { Z = 0f };
            var horizontalDistance = horizontal.Length();
            // A vanishing horizontal distance keeps a normalized vector (rare and fleeting), as the official code does.
            var horizontalDirection = horizontalDistance < DistanceEpsilon ? Vector3.UnitZ : horizontal / horizontalDistance;
            var positionOffsetFromSubject = new Vector3(
                horizontalDirection.X * _pitchCos,
                horizontalDirection.Y * _pitchCos,
                -_pitchSin) * _simulatedDistance;
            var idealCameraPosition = offsetSubjectPosition - positionOffsetFromSubject;
            var toIdeal = idealCameraPosition - simulatedPosition;
            var distanceToIdeal = toIdeal.Length();
            if (distanceToIdeal > _positionThreshold && distanceToIdeal > 0f)
            {
                var wanted = simulatedPosition + toIdeal / distanceToIdeal * (distanceToIdeal - _positionThreshold);
                simulatedPosition = Vector3.Lerp(simulatedPosition, wanted, Interpolant(_positionLag, deltaSeconds));
            }

            // Keep the simulated camera within the maximum distance, scaled down while zoomed in, rebuilt from the
            // subject-relative offset (llfollowcam.cpp:404-421).
            var zoomScale = MathF.Min(_simulatedDistance / _distance, 1f);
            var limit = MaximumDistanceFromSubject * zoomScale;
            if ((offsetSubjectPosition - simulatedPosition).Length() > limit)
            {
                simulatedPosition = offsetSubjectPosition - positionOffsetFromSubject * (limit / _simulatedDistance);
            }

            simulatedPosition = ApplyBehindness(_simulatedFocus, simulatedPosition, deltaSeconds);
            _simulatedPosition = simulatedPosition;
            _relativePosition = Vector3.Lerp(_relativePosition, Vector3.Transform(simulatedPosition - _subjectPosition, inverse), relativeLerp);
        }

        /// <summary>
        /// updateBehindnessConstraint (llfollowcam.cpp:453-502): outside the allowed slice behind the subject the
        /// horizontal camera offset turns back toward it by the lag-scaled excess. Both vectors are horizontal, so the
        /// shortest arc is a rotation about Z and the slerp toward identity scales its signed angle.
        /// </summary>
        private Vector3 ApplyBehindness(Vector3 focus, Vector3 cameraPosition, float deltaSeconds)
        {
            if (_behindnessAngle >= 180f - BehindnessEpsilon)
            {
                return cameraPosition;
            }

            var horizontalFromFocus = (cameraPosition - focus) with { Z = 0f };
            var horizontalDistance = horizontalFromFocus.Length();
            var back = Vector3.Transform(-Vector3.UnitX, _subjectRotation) with { Z = 0f };
            var backLength = back.Length();
            if (backLength < 1e-6f || horizontalDistance < 1e-6f)
            {
                return cameraPosition;
            }

            back *= horizontalDistance / backLength;
            var cross = back.X * horizontalFromFocus.Y - back.Y * horizontalFromFocus.X;
            var dot = Vector3.Dot(back, horizontalFromFocus);
            var signedAngle = MathF.Atan2(cross, dot);
            var angleDegrees = MathF.Abs(signedAngle) * (180f / MathF.PI);
            if (angleDegrees <= _behindnessAngle)
            {
                return cameraPosition;
            }

            var fraction = (angleDegrees - _behindnessAngle) / angleDegrees * Interpolant(_behindnessLag, deltaSeconds);
            var turned = Vector3.Transform(back, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, signedAngle * (1f - fraction)));
            var result = focus + turned;
            return result with { Z = cameraPosition.Z };
        }

        /// <summary>LLFollowCam::zoom (llfollowcam.cpp:517-552): positive clicks move away, in tenths of the distance.</summary>
        public void Zoom(float clicks)
        {
            var amount = clicks * _simulatedDistance * ZoomFactor;
            if (amount < MinimumZoomAmount && amount > -MinimumZoomAmount)
            {
                amount = amount < 0f ? -MinimumZoomAmount : MinimumZoomAmount;
            }

            _simulatedDistance += amount;
            ZoomedToMinimumDistance = false;
            if (_simulatedDistance < WorldFollowCamParams.MinimumDistance)
            {
                _simulatedDistance = WorldFollowCamParams.MinimumDistance;
                ZoomedToMinimumDistance = amount < 0f;
            }
            else if (_simulatedDistance > MaximumDistanceFromSubject)
            {
                _simulatedDistance = MaximumDistanceFromSubject;
            }
        }

        /// <summary>getSimulatedPosition/getSimulatedFocus (llfollowcam.cpp:640-652) against the current subject.</summary>
        public WorldCameraPose Pose(Vector3 subjectPosition, Quaternion subjectRotation) => new(
            subjectPosition + Vector3.Transform(_relativePosition, subjectRotation),
            subjectPosition + Vector3.Transform(_relativeFocus, subjectRotation));
    }
}
