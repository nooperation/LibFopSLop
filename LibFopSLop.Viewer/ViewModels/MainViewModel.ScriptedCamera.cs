using System.Diagnostics;
using System.Numerics;
using Avalonia.Threading;
using LibFopSLop.Avalonia.Services;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// FC1 scripted follow camera and SC1 sit camera. Follow parameters change only on SetFollowCamProperties /
    /// ClearFollowCamProperties, so they are rebuilt on those events; the per-frame part only resolves the subject
    /// rotation and the sit camera with a few dictionary lookups.
    /// </summary>
    public sealed partial class MainViewModel
    {
        // CAMERA_POSITION_THRESHOLD_SQUARED (llviewermessage.cpp:137).
        private const float SitCameraThresholdSquared = 0.001f * 0.001f;
        private (Guid ObjectId, Vector3 Eye, Vector3 At)? _sitCameraSpec;
        private bool _forceMouselookOnSit;
        private bool _seatedForCamera;
        private SceneEntity? _selfSceneEntity;
        private readonly FollowCameraSourceWatch _followSourceWatch = new();
        // The object that steers the camera now; empty without one.
        private Guid _followSource;
        // Seat rotation composed with the avatar's seat-relative rotation, or null standing; the self body uses it.
        private Quaternion? _selfSeatedRotation;

        /// <summary>The simulator parents the self avatar to a seat (LLVOAvatar::isSitting), whoever started the sit.</summary>
        private bool SelfParented => _selfSceneEntity is { ParentLocalId: not 0 };

        /// <summary>The active source's parameters (LLFollowCamMgr::getActiveFollowCamParams) go to the render camera.</summary>
        private void RefreshScriptedFollowCamera()
        {
            WorldFollowCamParams? parameters = null;
            Guid? active = null;
            try
            {
                if (_session.Client is { } client && client.Camera.ActiveSource is { } source)
                {
                    active = source;
                    foreach (var (sourceId, properties) in client.Camera.FollowedObjects)
                    {
                        if (sourceId == source)
                        {
                            parameters = WorldFollowCamParams.FromProperties(properties);
                            break;
                        }
                    }
                }
            }
            catch (InvalidOperationException)
            {
                // Between sessions: no scripted camera.
            }

            RenderCamera.ScriptedFollow = parameters;
            _followSource = parameters is null ? Guid.Empty : active ?? Guid.Empty;
            DiagnosticsHub.Record("follow-camera", "Scripted camera parameters changed.", new
            {
                active,
                parameters = DescribeFollowParameters(parameters),
            });
        }

        /// <summary>
        /// Once per frame: a source that vanished without a word (a vehicle deleted or returned under the avatar) loses the
        /// camera after a moment. While the own avatar is missing too, the scene is being loaded and nothing is counted.
        /// </summary>
        private void WatchFollowCameraSource()
        {
            if (_followSource == Guid.Empty || _selfSceneEntity is null)
            {
                _followSourceWatch.Reset();
                return;
            }

            var source = _followSource;
            if (_followSourceWatch.IsGone(source, RenderScene.TryGetObject(source, out _), Stopwatch.GetElapsedTime(0)) == false)
            {
                return;
            }

            _followSource = Guid.Empty;
            RenderCamera.ScriptedFollow = null;
            DiagnosticsHub.Record("follow-camera", "The object that steered the camera is gone.", new { source });
            if (_session.Client is { } client)
            {
                try
                {
                    // Another source may follow; its event brings the parameters
                    client.Camera.ReleaseSource(source);
                }
                catch (InvalidOperationException)
                {
                    // Between sessions
                }
            }
        }

        /// <summary>
        /// process_avatar_sit_response (llviewermessage.cpp:4235-4241): a sit target camera when eye and focus differ,
        /// and whether sitting forces mouselook.
        /// </summary>
        private void HandleSitCameraResponse(AvatarSitResponseEvent sit)
        {
            if (Vector3.DistanceSquared(sit.CameraEye, sit.CameraAt) > SitCameraThresholdSquared)
            {
                _sitCameraSpec = (sit.ObjectId, sit.CameraEye, sit.CameraAt);
            }

            _forceMouselookOnSit = sit.ForceMouselook;
        }

        /// <summary>
        /// The follow camera's subject rotation (the agent heading standing, the avatar's render rotation seated;
        /// llagentcamera.cpp:1368) and the resolved sit camera. Standing clears the sit camera
        /// (LLVOAvatar::getOffObject, llvoavatar.cpp:8271); sitting with llForceMouselook enters mouselook
        /// (llvoavatar.cpp:8135-8138).
        /// </summary>
        private (Quaternion Rotation, WorldCameraPose? SitCamera) ResolveCameraSubject(Vector3 heading)
        {
            WatchFollowCameraSource();
            var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.Atan2(heading.Y, heading.X));
            if (_selfSceneEntity is not { ParentLocalId: not 0 } self)
            {
                _selfSeatedRotation = null;
                if (_seatedForCamera)
                {
                    _seatedForCamera = false;
                    _sitCameraSpec = null;
                    _forceMouselookOnSit = false;
                }

                return (rotation, null);
            }

            if (_seatedForCamera == false)
            {
                _seatedForCamera = true;
                if (_forceMouselookOnSit && IsMouselook == false)
                {
                    Dispatcher.UIThread.Post(() => SetMouselook(true));
                    DiagnosticsHub.Record("follow-camera", "Sitting forced mouselook.", new { parent = self.ParentLocalId });
                }
            }

            if (_sceneLocalIds.TryGet(self.RegionHandle, self.ParentLocalId, out var seatSceneId)
                && RenderScene.TryGetObjectByLocalId(seatSceneId, out var seat)
                && seat is not null
                && TryResolveSceneRigid(seat, out _, out var seatRotation))
            {
                rotation = Quaternion.Normalize(seatRotation * (self.Rotation ?? Quaternion.Identity));
                _selfSeatedRotation = rotation;
            }
            else
            {
                _selfSeatedRotation = null;
            }

            WorldCameraPose? sitCamera = null;
            if (_sitCameraSpec is { } spec
                && RenderScene.TryGetObject(spec.ObjectId, out var reference)
                && reference is not null
                && TryResolveSceneRigid(reference, out var referencePosition, out var referenceRotation))
            {
                sitCamera = new WorldCameraPose(
                    referencePosition + Vector3.Transform(spec.Eye, referenceRotation),
                    referencePosition + Vector3.Transform(spec.At, referenceRotation));
            }

            return (rotation, sitCamera);
        }

        /// <summary>Diagnostics: replaces the scripted camera parameters (null drops them) without a script; <paramref name="source"/> is the object they belong to.</summary>
        internal void InjectScriptedCamera(WorldFollowCamParams? parameters, Guid source = default)
        {
            RenderCamera.ScriptedFollow = parameters;
            _followSource = parameters is null ? Guid.Empty : source;
        }

        /// <summary>Diagnostics: the sit camera an AvatarSitResponse with these offsets would set.</summary>
        internal void InjectSitCamera(Guid objectId, Vector3 eye, Vector3 at) =>
            HandleSitCameraResponse(new AvatarSitResponseEvent(objectId, false, Vector3.Zero, Quaternion.Identity, eye, at, false));

        // System.Numerics vectors are fields, which the diagnostics serializer skips; report them as arrays.
        private static object? DescribeFollowParameters(WorldFollowCamParams? parameters) => parameters is not { } value
            ? null
            : new
            {
                value.PositionLag,
                value.FocusLag,
                value.PositionThreshold,
                value.FocusThreshold,
                value.Distance,
                value.Pitch,
                focusOffset = new[] { value.FocusOffset.X, value.FocusOffset.Y, value.FocusOffset.Z },
                value.BehindnessAngle,
                value.BehindnessLag,
                value.PositionLocked,
                value.FocusLocked,
                position = value.Position is { } position ? new[] { position.X, position.Y, position.Z } : null,
                focus = value.Focus is { } focus ? new[] { focus.X, focus.Y, focus.Z } : null,
            };

        /// <summary>A new session starts without scripted or sit cameras.</summary>
        private void ResetScriptedCamera()
        {
            RenderCamera.ScriptedFollow = null;
            _followSource = Guid.Empty;
            _followSourceWatch.Reset();
            _sitCameraSpec = null;
            _forceMouselookOnSit = false;
            _seatedForCamera = false;
            _selfSceneEntity = null;
            _selfSeatedRotation = null;
        }

        /// <summary>Diagnostics snapshot of the scripted and sit cameras.</summary>
        internal object ScriptedCameraDiagnostics()
        {
            var (following, distance, sitCamera) = RenderCamera.CaptureFollowState();
            var pose = RenderCamera.CapturePose();
            return new
            {
                following,
                followDistance = distance,
                source = _followSource,
                sourceMissing = _followSourceWatch.IsMissing,
                parameters = DescribeFollowParameters(RenderCamera.ScriptedFollow),
                sitCameraActive = sitCamera,
                sitCameraSpec = _sitCameraSpec is { } spec
                    ? new { spec.ObjectId, eye = new[] { spec.Eye.X, spec.Eye.Y, spec.Eye.Z }, at = new[] { spec.At.X, spec.At.Y, spec.At.Z } }
                    : null,
                forceMouselook = _forceMouselookOnSit,
                seated = _seatedForCamera,
                eye = new[] { pose.Eye.X, pose.Eye.Y, pose.Eye.Z },
                focus = new[] { pose.Focus.X, pose.Focus.Y, pose.Focus.Z },
            };
        }
    }
}
