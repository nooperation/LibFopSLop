using System.Numerics;

namespace LibFopSLop.Client
{
    /// <summary>Read-only movement counters for diagnostics; they describe local sends, not simulator acceptance.</summary>
    public sealed record MovementDiagnostics(
        long AgentUpdatesSent,
        long TeleportSuppressedUpdates,
        MovementControls HeldControls,
        double? SecondsUntilControlExpiry,
        bool Crouching,
        bool Typing);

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

            _client.Rlv.DemandLocalTeleport(position);
            return GetConnectedSession().TeleportWithinRegionAsync(position, direction, cancellationToken);
        }

        /// <summary>Replaces the held controls until the next input, stop, sit, stand, or disconnect. Pass None to release all controls.</summary>
        public Task SetInputAsync(MovementControls controls, CancellationToken cancellationToken = default)
        {
            ValidateControls(controls);
            controls = _client.Rlv.FilterMovementControls(controls);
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

            controls = _client.Rlv.FilterMovementControls(controls);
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
        /// Sets the avatar's facing and look pitch from mouselook (radians; the pitch clamps to ±89°) and
        /// sends one AgentUpdate so the simulator and nearby viewers see the new orientation.
        /// </summary>
        public Task SetLookAsync(float yawRadians, float pitchRadians, CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().SetLookAsync(yawRadians, pitchRadians, cancellationToken);
        }

        /// <summary>
        /// Turns the avatar's body by a yaw delta (radians), keeping pitch, and sends one AgentUpdate.
        /// Mirrors LLAgent::yaw (llagent.cpp:1524-1530): a script holding either yaw control blocks the
        /// turn. Camera steering uses this instead of setting an absolute look direction.
        /// </summary>
        public Task YawAsync(float deltaYawRadians, CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().YawAsync(deltaYawRadians, cancellationToken);
        }

        /// <summary>
        /// Scales how fast held TurnLeft/TurnRight and LookUp/LookDown rotate, as a multiple (0-2) of the official
        /// 90 degrees per second (llagent.cpp:2053-2062). Keyboard input uses 1; an analog stick passes its deflection
        /// times the Game Control speed factor (0.5-2), as LLAgent::applyExternalActions does with
        /// mYawAmplitude/mPitchAmplitude. Takes effect on the next tick.
        /// </summary>
        public void SetTurnRates(float yawScale, float pitchScale)
        {
            GetConnectedSession().SetTurnRates(yawScale, pitchScale);
        }

        /// <summary>
        /// Sets or clears the AgentUpdate MOUSELOOK control flag (AGENT_CONTROL_MOUSELOOK), which the
        /// official viewer maintains while the camera is in first person.
        /// </summary>
        public Task SetMouselookAsync(bool enabled, CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().SetMouselookAsync(enabled, cancellationToken);
        }

        /// <summary>
        /// Sets the viewer's idle AFK state: the AgentUpdate AWAY control flag (AGENT_CONTROL_AWAY) plus
        /// the stop control on the transition, matching LLAgent::setAFK/clearAFK.
        /// </summary>
        public Task SetAwayAsync(bool enabled, CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().SetAwayAsync(enabled, cancellationToken);
        }

        /// <summary>
        /// Sends one AgentUpdate carrying the script-grabbed left-click control:
        /// AGENT_CONTROL_ML_LBUTTON_DOWN/UP in mouselook, AGENT_CONTROL_LBUTTON_DOWN/UP otherwise, matching
        /// the viewer's script_trigger_lbutton action and LLToolCompGun's grabbed branch
        /// (llviewerinput.cpp:931-967, lltoolcomp.cpp:748-756). Call it only when
        /// <see cref="ScriptsClient.LeftButtonGrabbed"/> says a script owns the button; the flag is ephemeral.
        /// </summary>
        public Task SetMouseButtonAsync(bool down, CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().SetMouseButtonAsync(down, cancellationToken);
        }

        /// <summary>
        /// Latches the crouch (the viewer's Shift+C toggle_down). While crouched every AgentUpdate holds
        /// the up-negative control, which ducks the avatar under obstacles; jumping or flying clears it
        /// (LLAgent::isCrouching, llagent.cpp:355-358, 787-800). <see cref="Crouching"/> reports the state.
        /// </summary>
        public Task SetCrouchAsync(bool enabled, CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().SetCrouchAsync(enabled, cancellationToken);
        }

        /// <summary>True while the latched crouch is active and the avatar is not flying.</summary>
        public bool Crouching => GetConnectedSession().Crouching;

        /// <summary>
        /// Walks in a straight line toward a grid-global point and completes within 1.5 metres horizontally.
        /// The avatar turns toward the target each tick and crosses region borders without changing destination.
        /// This is not pathfinding: it cannot route around obstacles, so callers should watch progress and cancel.
        /// </summary>
        public Task WalkToAsync(Vector3 globalPosition, CancellationToken cancellationToken = default)
        {
            return GetConnectedSession().WalkToGlobalAsync(globalPosition, cancellationToken);
        }

        /// <summary>Sets the simulator's walk/run state as always-run; turning it on is refused under <c>@alwaysrun</c>.</summary>
        public Task SetRunningAsync(bool running, CancellationToken cancellationToken = default)
        {
            return SetRunningAsync(running, false, cancellationToken);
        }

        /// <summary>
        /// Sets the simulator's walk/run state. The simulator has one flag for always-run and a temporary run (tap-tap
        /// and hold, analog stick); RLV refuses turning on always-run under <c>@alwaysrun</c> and a temporary run
        /// under <c>@temprun</c>.
        /// </summary>
        public Task SetRunningAsync(bool running, bool temporary, CancellationToken cancellationToken = default)
        {
            _client.Rlv.DemandRun(running, temporary);
            return QueueMotionAsync(MotionCommand.Run, running, cancellationToken);
        }

        /// <summary>Re-sends AgentThrottle with the viewer's fixed channel order (Resend, Land, Wind, Cloud, Task, Texture, Asset) in Kbps.</summary>
        public Task SetThrottleAsync(IReadOnlyList<float> ratesKbps, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(ratesKbps);
            return GetConnectedSession().SetThrottleAsync(ratesKbps, cancellationToken);
        }

        /// <summary>AgentUpdate State bit: the agent is typing (AGENT_STATE_TYPING, llagent.cpp:107).</summary>
        public const byte AgentStateTyping = 0x04;

        /// <summary>AgentUpdate State bit: the agent has a selection or the edit tool (AGENT_STATE_EDITING, llagent.cpp:108).</summary>
        public const byte AgentStateEditing = 0x10;

        /// <summary>AgentUpdate Flags bit: hide the active group title from others (AU_FLAGS_HIDETITLE, llviewermessage.cpp:160).</summary>
        public const byte AgentFlagHideTitle = 0x01;

        /// <summary>
        /// Replaces the AgentUpdate State bits (<see cref="AgentStateTyping"/>, <see cref="AgentStateEditing"/>) and the
        /// caller-owned Flags (<see cref="AgentFlagHideTitle"/>; the library adds AU_FLAGS_CLIENT_AUTOPILOT itself while a
        /// walk-to or sit approach steers), then sends one update immediately.
        /// </summary>
        public Task SetAgentStateAsync(byte state, byte flags = 0, CancellationToken cancellationToken = default)
        {
            ValidateAgentState(state, flags);
            return GetConnectedSession().SetAgentStateAsync(state, flags, cancellationToken);
        }

        /// <summary>
        /// Sets or clears AGENT_STATE_EDITING, kept while the agent has a visible selection or the edit tool is active
        /// (LLAgent::getRenderState, llagent.cpp:2228-2247). Other state bits keep their values; an unchanged value
        /// sends nothing.
        /// </summary>
        public Task SetEditingAsync(bool editing, CancellationToken cancellationToken = default) =>
            GetConnectedSession().SetAgentStateAsync(editing ? AgentStateEditing : (byte)0, 0, cancellationToken, stateMask: AgentStateEditing, flagsMask: 0);

        /// <summary>
        /// Sets or clears AU_FLAGS_HIDETITLE (the RenderHideGroupTitle preference, llviewermessage.cpp:3270-3274): nearby
        /// viewers drop the active group title from the agent's name tag. An unchanged value sends nothing.
        /// </summary>
        public Task SetHideGroupTitleAsync(bool hide, CancellationToken cancellationToken = default) =>
            GetConnectedSession().SetAgentStateAsync(0, hide ? AgentFlagHideTitle : (byte)0, cancellationToken, stateMask: 0, flagsMask: AgentFlagHideTitle);

        internal static void ValidateAgentState(byte state, byte flags)
        {
            if ((state & ~(AgentStateTyping | AgentStateEditing)) != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(state), state, "Only AgentStateTyping (0x04) and AgentStateEditing (0x10) are defined.");
            }

            if ((flags & ~AgentFlagHideTitle) != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(flags), flags, "Only AgentFlagHideTitle (0x01) is caller-owned; the library sets the autopilot flag.");
            }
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
            _client.Rlv.DemandFly(flying);
            return QueueMotionAsync(MotionCommand.Fly, flying, cancellationToken);
        }

        public Task SitOnGroundAsync(CancellationToken cancellationToken = default)
        {
            _client.Rlv.DemandSitOnGround();
            return QueueMotionAsync(MotionCommand.Sit, false, cancellationToken);
        }

        public Task StandAsync(CancellationToken cancellationToken = default)
        {
            _client.Rlv.DemandStand();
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

            _client.Rlv.DemandSitOn(objectId);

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
