using System;
using System.Diagnostics;
using System.Numerics;
using System.Threading.Tasks;
using LibFopSLop.Avalonia.World;
using LibFopSLop.Client;

namespace LibFopSLop.Avalonia.ViewModels
{
    /// <summary>
    /// The agent's look-at attention (LLAgentCamera::updateLookAt and the setLookAt call sites): idle, cursor
    /// freelook, camera focus, customize, auto-listen and respond targets. The library resolves priorities, timeouts
    /// and the 4 Hz / 5 cm send gate; this side picks the target once per frame with a few vector operations and
    /// re-poses our own head only when the accepted target changes.
    /// </summary>
    public partial class MainViewModel
    {
        // llagentcamera.cpp:1178 (velocity above 2 m/s), :1186 (2 m ahead), :1214-1220 (YawFromMousePosition and
        // PitchFromMousePosition, both 90 degrees by default).
        private const float LookAtIdleSpeedSquared = 4f;
        private const float LookAtIdleDistance = 2f;
        private const float LookAtMouseYawRadians = 90f * MathF.PI / 180f;
        private const float LookAtMousePitchRadians = 90f * MathF.PI / 180f;
        // The official test is the frame's mouse velocity stat below 0.01; pointer events and frames are not in step
        // here, so a pointer counts as still once it has not moved for a tenth of a second.
        private const double LookAtMouseStillSeconds = 0.1;
        // LimitLookAtTarget / LimitLookAtTargetDistance (on, 2 m): object targets are sent as a point at most 2 m from
        // the head (llhudeffectlookat.cpp:428-450).
        private const float LimitLookAtTargetDistance = 2f;
        // LLAgent::heardChat / startTyping: respond only within 2 s of the last chat (llagent.cpp:2175-2185).
        private const double LookAtRespondSeconds = 2.0;
        private const float LookAtLocalMoveThresholdSquared = 0.05f * 0.05f;

        private Vector3 _lookAtLastBodyAxis;
        private bool _lookAtFocusActive;
        private bool _customizingAppearance;
        private Guid _lastChatterId;
        private long _lastChatTimestamp;
        // What our own head was last posed at, so a per-frame target only re-poses on a real change.
        private byte _localLookAtType;
        private Guid _localLookAtTarget;
        private Vector3 _localLookAtOffset;

        /// <summary>
        /// Called once per frame after the camera update (LLAgent::updateAgentPosition → updateLookAt). Allocation-free
        /// unless a packet is sent or the head target changes.
        /// </summary>
        public void UpdateAgentLookAt(WorldLookAtPointer pointer)
        {
            var client = _session.Client;
            var selfId = _selfId;
            if (client is null || selfId == Guid.Empty || State != SessionState.Connected || _settings.WorldLookAtHints == false)
            {
                return;
            }

            if (client.Effects.ExpireLookAt(out var expired, _sessionLifetime.Token))
            {
                ObserveLookAtSend(expired);
                ClearLocalAgentLookAt();
            }

            if (_isMouselook)
            {
                // The mouselook path owns the look-at and sends on view rotation (UpdateMouselookLookAt).
                return;
            }

            if (RenderScene.TryGetObject(selfId, out var self) == false || self is null)
            {
                return;
            }

            // Camera focus (alt-zoom on an object or point) and customize mode (the avatar looks at the camera) send
            // FOCUS; leaving them sends CLEAR (llagentcamera.cpp:1553-1557,2698-2725).
            var pose = RenderCamera.CapturePose();
            Vector3? focusPoint = _customizingAppearance ? pose.Eye : RenderCamera.FocusPoint;
            if (focusPoint is { } focus)
            {
                _lookAtFocusActive = true;
                SetAgentLookAt(client, selfId, ViewerEffectLookAtTarget.Focus, Guid.Empty, LimitLookAtPoint(self, focus));
            }
            else if (_lookAtFocusActive)
            {
                _lookAtFocusActive = false;
                ObserveLookAtSend(client.Effects.ClearLookAtAsync(_sessionLifetime.Token));
                ClearLocalAgentLookAt();
            }

            var bodyRotation = NormalizedRotation(self.Rotation);
            var bodyAxis = Vector3.Transform(Vector3.UnitX, bodyRotation);
            var bodySteady = Vector3.Dot(bodyAxis, _lookAtLastBodyAxis) > 0.95f;
            _lookAtLastBodyAxis = bodyAxis;
            var pointerStill = pointer.LastMoveTimestamp == 0
                || Stopwatch.GetElapsedTime(pointer.LastMoveTimestamp).TotalSeconds >= LookAtMouseStillSeconds;
            if (pointerStill && bodySteady)
            {
                // Idle: along the travel direction above 2 m/s, else 2 m ahead in the agent frame (the seat while
                // sitting), as an offset in the avatar's root frame (llagentcamera.cpp:1174-1196).
                var inverseBody = Quaternion.Conjugate(bodyRotation);
                Vector3 offset;
                if (self.Velocity.LengthSquared() > LookAtIdleSpeedSquared)
                {
                    offset = Vector3.Transform(self.Velocity, inverseBody);
                }
                else
                {
                    var lookRotation = IsSeated || SelfParented
                        ? bodyRotation
                        : Quaternion.CreateFromAxisAngle(Vector3.UnitZ, HeadingYaw(client.Avatar.Heading));
                    offset = Vector3.Transform(Vector3.Transform(new Vector3(LookAtIdleDistance, 0f, 0f), lookRotation), inverseBody);
                }

                SetAgentLookAt(client, selfId, ViewerEffectLookAtTarget.Idle, selfId, offset);
                return;
            }

            if (pointer.Inside == false || _customizingAppearance)
            {
                return;
            }

            if (FreeLookAxis(pose, pointer.X, pointer.Y) is { } axis)
            {
                SetAgentLookAt(client, selfId, ViewerEffectLookAtTarget.FreeLook, selfId, axis);
            }
        }

        /// <summary>
        /// Freelook: the camera frame yawed and then pitched toward the cursor, 45 degrees at the view edges, as an
        /// absolute world axis from the head (llagentcamera.cpp:1205-1226). <paramref name="x"/> and <paramref name="y"/>
        /// are 0..1 from the top-left of the world view. Null for a degenerate camera.
        /// </summary>
        internal static Vector3? FreeLookAxis(WorldCameraPose pose, float x, float y)
        {
            var forward = pose.Focus - pose.Eye;
            if (forward.LengthSquared() < 1e-8f)
            {
                return null;
            }

            forward = Vector3.Normalize(forward);
            var left = Vector3.Cross(pose.Up, forward);
            if (left.LengthSquared() < 1e-8f)
            {
                return null;
            }

            left = Vector3.Normalize(left);
            var up = Vector3.Cross(forward, left);
            // LLCoordFrame::yaw/pitch with the official signs: cursor right turns right, cursor up looks up.
            var yaw = Quaternion.CreateFromAxisAngle(up, -(x - 0.5f) * LookAtMouseYawRadians);
            forward = Vector3.Transform(forward, yaw);
            left = Vector3.Transform(left, yaw);
            var pitch = Quaternion.CreateFromAxisAngle(left, -(0.5f - y) * LookAtMousePitchRadians);
            return Vector3.Transform(forward, pitch);
        }

        /// <summary>
        /// LLAgent::heardChat: audible chat from anyone else turns the head, half the time, toward the previous chatter
        /// (the official reads mLastChatterID before updating it). A chatter we cannot see is skipped; the official
        /// would look at the region origin.
        /// </summary>
        private void NoteHeardChat(Guid sourceId)
        {
            if (sourceId == Guid.Empty || sourceId == _selfId)
            {
                return;
            }

            if (Random.Shared.Next(2) == 0
                && _lastChatterId != Guid.Empty
                && _session.Client is { } client
                && _settings.WorldLookAtHints
                && _isMouselook == false
                && RenderScene.TryGetObject(_selfId, out var self) && self is not null
                && RenderScene.TryGetObject(_lastChatterId, out var chatter) && chatter is not null)
            {
                SetAgentLookAt(client, _selfId, ViewerEffectLookAtTarget.AutoListen, Guid.Empty, LimitLookAtPoint(self, chatter.Position));
            }

            _lastChatterId = sourceId;
            _lastChatTimestamp = Stopwatch.GetTimestamp();
        }

        /// <summary>LLAgent::startTyping: starting to type within 2 s of an avatar's chat looks at that avatar.</summary>
        private void NoteStartTyping()
        {
            if (_lastChatterId == Guid.Empty
                || _lastChatTimestamp == 0
                || Stopwatch.GetElapsedTime(_lastChatTimestamp).TotalSeconds >= LookAtRespondSeconds
                || _session.Client is not { } client
                || _settings.WorldLookAtHints == false
                || _isMouselook)
            {
                return;
            }

            if (RenderScene.TryGetObject(_selfId, out var self) && self is not null
                && RenderScene.TryGetObject(_lastChatterId, out var chatter) && chatter is not null
                && chatter.Shape == WorldPrimitiveShape.Avatar)
            {
                SetAgentLookAt(client, _selfId, ViewerEffectLookAtTarget.Respond, Guid.Empty, LimitLookAtPoint(self, chatter.Position));
            }
        }

        /// <summary>
        /// Sends through the library's priority and timeout table and, when accepted, poses our own head the same way
        /// (LLAgentCamera::setLookAt applies locally before the simulator relays it).
        /// </summary>
        private bool SetAgentLookAt(SecondLifeClient client, Guid selfId, ViewerEffectLookAtTarget type, Guid targetId, Vector3 offset)
        {
            if (client.Effects.TryLookAt(type, targetId, offset, out var send, _sessionLifetime.Token) == false)
            {
                return false;
            }

            ObserveLookAtSend(send);
            if ((byte)type != _localLookAtType
                || targetId != _localLookAtTarget
                || Vector3.DistanceSquared(offset, _localLookAtOffset) > LookAtLocalMoveThresholdSquared)
            {
                _localLookAtType = (byte)type;
                _localLookAtTarget = targetId;
                _localLookAtOffset = offset;
                InjectLookAt(selfId, targetId, offset, (byte)type);
            }

            return true;
        }

        /// <summary>Drops our own head target and forgets it, so the next accepted target re-poses.</summary>
        private void ClearLocalAgentLookAt()
        {
            _localLookAtType = 0;
            _localLookAtTarget = Guid.Empty;
            _localLookAtOffset = default;
            if (_selfId != Guid.Empty)
            {
                RemoveAvatarLookAt(_selfId);
            }
        }

        /// <summary>
        /// A region point pulled to at most 2 m from our head along the same direction (LimitLookAtTarget); the exact
        /// point when the preference is off.
        /// </summary>
        private Vector3 LimitLookAtPoint(WorldSceneObject self, Vector3 point)
        {
            return _settings.WorldLimitLookAtTarget
                ? LimitLookAtPoint(self.Position + new Vector3(0f, 0f, AvatarPointAtHeadHeight), point)
                : point;
        }

        internal static Vector3 LimitLookAtPoint(Vector3 head, Vector3 point)
        {
            var delta = point - head;
            var distance = delta.Length();
            return distance > LimitLookAtTargetDistance
                ? head + (delta * (LimitLookAtTargetDistance / distance))
                : point;
        }

        /// <summary>An object-local look target as the limited region point, or null when the object is not in the scene.</summary>
        private Vector3? LimitLookAtObject(Guid objectId, Vector3 localOffset)
        {
            if (RenderScene.TryGetObject(_selfId, out var self) == false || self is null
                || RenderScene.TryGetObject(objectId, out var target) == false || target is null)
            {
                return null;
            }

            var point = target.Position + Vector3.Transform(localOffset, NormalizedRotation(target.Rotation));
            return LimitLookAtPoint(self, point);
        }

        private static Quaternion NormalizedRotation(Quaternion rotation)
        {
            return rotation.LengthSquared() < 0.000001f ? Quaternion.Identity : Quaternion.Normalize(rotation);
        }

        private static float HeadingYaw(Vector3 heading)
        {
            return heading.X == 0f && heading.Y == 0f ? 0f : MathF.Atan2(heading.Y, heading.X);
        }

        private static void ObserveLookAtSend(Task send)
        {
            if (send.IsCompleted == false)
            {
                _ = ObserveLookAtSendAsync(send);
            }
            else if (send.IsFaulted)
            {
                _ = send.Exception;
            }
        }

        private static async Task ObserveLookAtSendAsync(Task send)
        {
            try
            {
                await send.ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is OperationCanceledException or InvalidOperationException)
            {
            }
        }
    }
}
