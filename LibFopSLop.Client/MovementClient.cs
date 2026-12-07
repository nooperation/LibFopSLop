using System.Numerics;

namespace LibFopSLop.Client
{
    /// <summary>Read-only movement counters for diagnostics; they describe local sends, not simulator acceptance.</summary>
    public sealed record MovementDiagnostics(
        long AgentUpdatesSent,
        long TeleportSuppressedUpdates,
        MovementControls HeldControls,
        double? SecondsUntilControlExpiry);

    public sealed class MovementClient
    {
        private readonly SecondLifeClient _client;

        internal MovementClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>Local AgentUpdate send counters and the currently held movement controls.</summary>
        public MovementDiagnostics Diagnostics => GetConnectedSession().GetMovementDiagnostics();

        private ClientSession GetConnectedSession()
        {
            return _client.GetConnectedSession();
        }

        /// <summary>Teleports within the current 256-meter region and requires TeleportLocal, not an ACK. Clears held input; stand first.</summary>
        public Task<LocalTeleportResult> TeleportWithinRegionAsync(Vector3 position, Vector3? lookAt = null, CancellationToken cancellationToken = default)
        {
            var direction = lookAt ?? Vector3.UnitY;
            if (ClientSession.IsFiniteTeleportVector(position) == false || position.X < 0 || position.X >= 256 || position.Y < 0 || position.Y >= 256 || position.Z < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(position));
            }
            if (ClientSession.IsFiniteTeleportVector(direction) == false || direction.LengthSquared() < 0.000001f || float.IsFinite(direction.LengthSquared()) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(lookAt));
            }
            return GetConnectedSession().TeleportWithinRegionAsync(position, direction, cancellationToken);
        }

        /// <summary>Replaces the held controls until the next input, stop, sit, stand, or disconnect. Pass None to release all controls.</summary>
        public Task SetInputAsync(MovementControls controls, CancellationToken cancellationToken = default)
        {
            ValidateControls(controls);
            return GetConnectedSession().QueueMotionAsync(MotionCommand.Move, controls, null, false, cancellationToken);
        }

        private static void ValidateControls(MovementControls controls)
        {
            const MovementControls known = MovementControls.Forward | MovementControls.Backward | MovementControls.StrafeLeft | MovementControls.StrafeRight
                | MovementControls.Up | MovementControls.Down | MovementControls.LookUp | MovementControls.LookDown | MovementControls.TurnLeft | MovementControls.TurnRight
                | MovementControls.NudgeForward | MovementControls.NudgeBackward | MovementControls.NudgeLeft | MovementControls.NudgeRight;
            if ((controls & ~known) != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(controls));
            }
        }

        /// <summary>Replaces held input for a short pulse, then releases it. Use SetInputAsync for press/release controls.</summary>
        public Task PulseAsync(MovementControls controls, TimeSpan duration, CancellationToken cancellationToken = default)
        {
            ValidateControls(controls);
            if (duration < TimeSpan.FromMilliseconds(100) || duration > TimeSpan.FromSeconds(5))
            {
                throw new ArgumentOutOfRangeException(nameof(duration), "Use a movement hold between 100 milliseconds and five seconds.");
            }

            return GetConnectedSession().QueueMotionAsync(MotionCommand.Move, controls, duration, false, cancellationToken);
        }

        /// <summary>Replaces the current input with a short upward press. Jumps on land or briefly ascends in flight without changing flight mode.</summary>
        public Task JumpAsync(CancellationToken cancellationToken = default)
        {
            return PulseAsync(MovementControls.Up, TimeSpan.FromMilliseconds(200), cancellationToken);
        }

        /// <summary>Clears held input and sends the simulator's stop control without changing flight mode.</summary>
        public Task StopAsync(CancellationToken cancellationToken = default)
        {
            return QueueMotionAsync(MotionCommand.Stop, false, cancellationToken);
        }

        /// <summary>Turns the avatar to face a horizontal direction and sends the rotation immediately.</summary>
        public Task TurnTowardAsync(Vector3 direction, CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().TurnTowardAsync(direction, cancellationToken);
        }

        /// <summary>
        /// Walks in a straight line toward a grid-global point and completes within 1.5 metres horizontally.
        /// The avatar turns toward the target each tick and crosses region borders without changing destination.
        /// This is not pathfinding: it cannot route around obstacles, so callers should watch progress and cancel.
        /// </summary>
        public Task WalkToAsync(Vector3 globalPosition, CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().WalkToGlobalAsync(globalPosition, cancellationToken);
        }

        public Task SetRunningAsync(bool running, CancellationToken cancellationToken = default)
        {
            return QueueMotionAsync(MotionCommand.Run, running, cancellationToken);
        }

        /// <summary>Re-sends AgentThrottle with the viewer's fixed channel order (Resend, Land, Wind, Cloud, Task, Texture, Asset) in Kbps.</summary>
        public Task SetThrottleAsync(IReadOnlyList<float> ratesKbps, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(ratesKbps);
            return GetConnectedSession().SetThrottleAsync(ratesKbps, cancellationToken);
        }

        /// <summary>
        /// Sets the AgentUpdate State byte (0 walking, 1 mouselook, 2 typing) and Flags (1 hide title,
        /// 2 client autopilot), then sends one update immediately.
        /// </summary>
        public Task SetAgentStateAsync(byte state, byte flags = 0, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(state, (byte)2);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(flags, (byte)3);
            return GetConnectedSession().SetAgentStateAsync(state, flags, cancellationToken);
        }

        /// <summary>
        /// The draw distance sent as AgentUpdate.Far (viewer RenderFarClip, default 256 m). The simulator uses it as
        /// the interest-list radius for object and avatar updates.
        /// </summary>
        public float DrawDistance => GetConnectedSession().DrawDistance;

        /// <summary>Changes the draw distance and sends one AgentUpdate immediately.</summary>
        public Task SetDrawDistanceAsync(float meters, CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().SetDrawDistanceAsync(meters, cancellationToken);
        }

        public Task SetFlyingAsync(bool flying, CancellationToken cancellationToken = default)
        {
            return QueueMotionAsync(MotionCommand.Fly, flying, cancellationToken);
        }

        public Task SitOnGroundAsync(CancellationToken cancellationToken = default)
        {
            return QueueMotionAsync(MotionCommand.Sit, false, cancellationToken);
        }

        public Task StandAsync(CancellationToken cancellationToken = default)
        {
            return QueueMotionAsync(MotionCommand.Stand, false, cancellationToken);
        }

        public Task<SceneEntity> SitOnAsync(Guid objectId, CancellationToken cancellationToken = default)
        {
            return SitOnAsync(objectId, Vector3.Zero, cancellationToken);
        }

        /// <summary>Requests an observed root seat, walks its approved approach when needed, and confirms simulator avatar parenting.</summary>
        public async Task<SceneEntity> SitOnAsync(Guid objectId, Vector3 offset, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(objectId, Guid.Empty);
            if (float.IsFinite(offset.X) == false || float.IsFinite(offset.Y) == false || float.IsFinite(offset.Z) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(offset));
            }

            var session = GetConnectedSession();
            return await session.SitOnObjectAsync(objectId, offset, () => _client.Subscribe<AvatarSitResponseEvent>(),
                () => _client.Subscribe<AvatarChangedEvent>(), cancellationToken).ConfigureAwait(false);
        }

        private Task QueueMotionAsync(MotionCommand command, bool enabled, CancellationToken token)
        {
            return GetConnectedSession().QueueMotionAsync(command, MovementControls.None, TimeSpan.Zero, enabled, token);
        }
    }
}
