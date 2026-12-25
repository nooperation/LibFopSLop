using System.Numerics;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private sealed partial class MovementController(ClientSession session)
        {
            private const int QueueLimit = 8;
            private const uint FastForward = 1 << 10;
            private const uint FastStrafe = 1 << 11;
            private const uint FastVertical = 1 << 12;
            private const uint Fly = 1 << 13;
            private const uint Stop = 1 << 14;
            private const uint Stand = 1 << 16;
            private const uint SitOnGround = 1 << 17;
            private static readonly Guid s_busyAnimation = AnimationsClient.DoNotDisturbAnimationId;

            // Only the queue count is shared across callers and the session actor.
            private int _queuedMotion;

            private MovementControls _heldControls;
            private bool _flying;
            private bool _mouselook;
            private bool _away;
            // LLAgent::mCrouch (llagent.cpp:357-358): Shift+C latches it, jump and flying clear it, and
            // while crouched the main loop sends a per-frame moveUp(-1) (llappviewer.cpp:1549-1552).
            private bool _crouched;
            private long _agentUpdatesSent;
            private long _teleportSuppressedUpdates;

            // AGENT_CONTROL_MOUSELOOK: the official viewer sets it while the camera is in first person.
            private const uint MouseLookControl = 0x00040000;

            // AGENT_CONTROL_AWAY: the viewer's idle AFK state (indra_constants.h).
            private const uint AwayControl = 0x08000000;

            // Script-grabbed left-click controls, one update per edge (indra_constants.h:354-357).
            private const uint LeftButtonDown = 0x10000000;
            private const uint LeftButtonUp = 0x20000000;
            private const uint MouseLookLeftButtonDown = 0x40000000;
            private const uint MouseLookLeftButtonUp = 0x80000000;

            public bool Flying => _flying;
            public Vector3 Heading => CreateHeading(_yaw, _pitch);

            /// <summary>LLAgent::isCrouching: the latched crouch, inactive while flying.</summary>
            public bool Crouching => _crouched && _flying == false;

            // LLAgent turns at YAW_RATE (90°/s) every rendered frame, while this controller only integrates the held turn
            // keys on its 100 ms tick. Publishing the turn state lets readers on other threads extrapolate the heading to
            // the current instant, so the body and camera rotate continuously instead of stepping ten times a second.
            private HeadingState _headingState = new(0, 0, 0, 0, 1, 1, TimeSpan.Zero, null);

            private sealed record HeadingState(float Yaw, float Pitch, int YawAxis, int PitchAxis, float YawRate, float PitchRate, TimeSpan UpdatedAt, TimeSpan? ExpiresAt);

            // Held turn/look rates as fractions of YAW_RATE/PITCH_RATE (90 degrees/s, llagent.cpp:2053-2062). Keys hold
            // 1; an analog stick sets its deflection, as LLAgent::moveYaw/movePitch store the magnitude in mYawKey/mPitchKey.
            private float _yawRate = 1f;
            private float _pitchRate = 1f;

            public void SetTurnRates(float yaw, float pitch)
            {
                Volatile.Write(ref _yawRate, yaw);
                Volatile.Write(ref _pitchRate, pitch);
            }

            private static Vector3 CreateHeading(float yaw, float pitch)
            {
                return new Vector3(MathF.Cos(pitch) * MathF.Cos(yaw), MathF.Cos(pitch) * MathF.Sin(yaw), MathF.Sin(pitch));
            }

            /// <summary>The heading extrapolated from the last tick by the turn keys still held, as of <paramref name="now"/>.</summary>
            public Vector3 PredictHeading(TimeSpan now)
            {
                var state = Volatile.Read(ref _headingState);
                var end = state.ExpiresAt is { } expires && now > expires ? expires : now;

                // Never run further ahead than a few missed ticks; a stalled session must not spin the avatar.
                var seconds = (float)Math.Clamp((end - state.UpdatedAt).TotalSeconds, 0, 0.5);
                var angle = seconds * (MathF.PI / 2);
                // The official pitch limits sit just inside the poles (89 degrees), mouselook clamp included.
                var pitch = Math.Clamp(state.Pitch + angle * state.PitchRate * state.PitchAxis, -1.5533431f, 1.5533431f);
                return CreateHeading(state.Yaw + angle * state.YawRate * state.YawAxis, pitch);
            }

            private void PublishHeading()
            {
                var state = new HeadingState(
                    _yaw,
                    _pitch,
                    Axis(MovementControls.TurnLeft, MovementControls.TurnRight),
                    Axis(MovementControls.LookUp, MovementControls.LookDown),
                    Volatile.Read(ref _yawRate),
                    Volatile.Read(ref _pitchRate),
                    _headingUpdated,
                    _controlsExpire);
                Volatile.Write(ref _headingState, state);
            }

            /// <summary>RenderFarClip equivalent sent as AgentUpdate.Far; the viewer default is 256 m.</summary>
            public float DrawDistance => _drawDistance;
            private float _drawDistance = session._services.InitialDrawDistance;
            private bool _repeatNeutral;
            private TimeSpan? _controlsExpire;
            private TimeSpan _headingUpdated;
            private TimeSpan _nextAgentUpdate;
            private float _yaw;
            private float _pitch;

            private bool _running;
            private bool _runSent;
            private byte _renderState;
            private byte _agentFlags;

            /// <summary>
            /// The AgentUpdate Flags: the caller's bits plus AU_FLAGS_CLIENT_AUTOPILOT (0x02) while a walk-to or sit
            /// approach steers the agent (gAgent.getAutoPilot(), llviewermessage.cpp:3275-3278).
            /// </summary>
            private byte CurrentAgentFlags => _approach is null ? _agentFlags : (byte)(_agentFlags | AgentUpdateFlagClientAutopilot);

            internal const byte AgentUpdateFlagHideTitle = 0x01;
            internal const byte AgentUpdateFlagClientAutopilot = 0x02;
            private uint? _runSequence;

            public void InitializeAvatar(LoginData login, Movement movement)
            {
                session._circuit.Send(MessageId.AgentThrottle, SimMessages.Throttle(login.CircuitCode, login.Agent, login.Session, session._throttleBandwidthKbps), true, true, session.Now);
                // Every region is told the size on arrival (process_agent_movement_complete, llviewermessage.cpp:3034)
                var viewport = session._viewportSize is { } size
                    ? SimMessages.AgentHeightWidth(login.Agent, login.Session, login.CircuitCode, size.Height, size.Width)
                    : SimMessages.Viewport(login.CircuitCode, login.Agent, login.Session);
                session._circuit.Send(MessageId.AgentHeightWidth, viewport, true, false, session.Now);
                if (session._fieldOfView is { } fieldOfView)
                {
                    session._circuit.Send(MessageId.AgentFOV, SimMessages.AgentFOV(login.Agent, login.Session, login.CircuitCode, fieldOfView), true, false, session.Now);
                }

                var look = movement.LookAt;
                _yaw = MathF.Atan2(look.Y, look.X);
                _pitch = MathF.Atan2(look.Z, new Vector2(look.X, look.Y).Length());
                _headingUpdated = session.Now;
                SendAgentUpdate(login, movement, true);
                session._circuit.Send(MessageId.AgentAnimation, SimMessages.StopAnimation(login.Agent, login.Session, s_busyAnimation), true, false, session.Now);
                SendRunMode(login);
            }

            public Task QueueMotionAsync(MotionCommand command, MovementControls controls, TimeSpan? duration, bool enabled, CancellationToken token)
            {
                return QueueMotionRequest(new ChangeMotion(command, controls, duration, enabled, token, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)));
            }

            public void SetRenderState(byte state, byte flags)
            {
                _renderState = state;
                _agentFlags = flags;
            }

            public void SetRenderState(byte state)
            {
                _renderState = state;
            }

            public Task SetRenderStateAsync(byte state, byte flags, CancellationToken token, byte stateMask = 0xFF, byte flagsMask = 0xFF)
            {
                var request = new ChangeMotion(
                    MotionCommand.UpdateState,
                    MovementControls.None,
                    null,
                    false,
                    token,
                    new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
                {
                    State = state,
                    Flags = flags,
                    StateMask = stateMask,
                    FlagsMask = flagsMask,
                };
                return QueueMotionRequest(request);
            }

            public Task SetDrawDistanceAsync(float meters, CancellationToken token)
            {
                var request = new ChangeMotion(
                    MotionCommand.UpdateDrawDistance,
                    MovementControls.None,
                    null,
                    false,
                    token,
                    new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
                {
                    DrawDistance = meters
                };
                return QueueMotionRequest(request);
            }

            private Task QueueMotionRequest(ChangeMotion request)
            {
                var token = request.Token;
                token.ThrowIfCancellationRequested();
                if (Interlocked.Increment(ref _queuedMotion) > QueueLimit)
                {
                    Interlocked.Decrement(ref _queuedMotion);
                    throw new InvalidOperationException("The movement queue is full.");
                }

                if (session.WriteInbox(request) == false)
                {
                    Interlocked.Decrement(ref _queuedMotion);
                    throw new InvalidOperationException("The session has closed.");
                }

                return request.Completion.Task.WaitAsync(token);
            }

            public void RejectClosed(ChangeMotion request)
            {
                Interlocked.Decrement(ref _queuedMotion);
                request.Completion.TrySetException(new InvalidOperationException("The session has closed."));
            }

            public void Handle(ChangeMotion request)
            {
                Interlocked.Decrement(ref _queuedMotion);
                if (request.Token.IsCancellationRequested == true)
                {
                    request.Completion.TrySetCanceled(request.Token);
                    return;
                }

                if (session._ready == false || session._closing == true || session._login is not { } login || session._movement is not { } movement)
                {
                    request.Completion.TrySetException(new InvalidOperationException("Movement requires a ready session."));
                    return;
                }

                if (session._pendingLocalTeleport is not null)
                {
                    request.Completion.TrySetException(new LocalTeleportException("LocalTeleportInProgress"));
                    return;
                }

                var now = session.Now;
                AdvanceHeading(now);
                if (request.Command == MotionCommand.ReleaseApproach)
                {
                    if (_approach?.Token == request.ApproachOwner)
                    {
                        CancelApproach();
                        _repeatNeutral = true;
                        SendAgentUpdate(login, movement, false, Stop);
                    }

                    request.Completion.TrySetResult();
                    return;
                }
                if (CancelsApproach(request.Command))
                {
                    CancelApproach();
                }

                uint pulse = 0;
                switch (request.Command)
                {
                    case MotionCommand.Approach:
                        BeginApproach(request);
                        SendAgentUpdate(login, movement, false);
                        return;
                    case MotionCommand.TurnTo:
                        _yaw = MathF.Atan2(request.Target.Y, request.Target.X);
                        _headingUpdated = now;
                        SendAgentUpdate(login, movement, false);
                        request.Completion.TrySetResult();
                        return;
                    case MotionCommand.SetLook:
                        _yaw = request.LookYaw;
                        // The official mouselook pitch clamps just inside the poles (89 degrees).
                        _pitch = Math.Clamp(request.LookPitch, -1.5533431f, 1.5533431f);
                        _headingUpdated = now;
                        SendAgentUpdate(login, movement, false);
                        request.Completion.TrySetResult();
                        return;
                    case MotionCommand.Yaw:
                        // LLAgent::yaw: a script holding either yaw control (bits 8/9) blocks the turn
                        // entirely, even when the control is passed on to the agent
                        // (llagent.cpp:1524-1530,3502-3506).
                        if (session.IsControlGrabbed(8) == false && session.IsControlGrabbed(9) == false)
                        {
                            _yaw = MathF.IEEERemainder(_yaw + request.YawDelta, MathF.Tau);
                            _headingUpdated = now;
                            SendAgentUpdate(login, movement, false);
                        }

                        request.Completion.TrySetResult();
                        return;
                    case MotionCommand.SetMouselook:
                        _mouselook = request.MouseLookEnabled;
                        SendAgentUpdate(login, movement, false);
                        request.Completion.TrySetResult();
                        return;
                    case MotionCommand.SetAway:
                        _away = request.AwayEnabled;
                        if (_away)
                        {
                            // LLAgent::setAFK also sends the stop control with the away bit.
                            ClearHeldControls();
                        }

                        SendAgentUpdate(login, movement, false, _away ? Stop : 0);
                        request.Completion.TrySetResult();
                        return;
                    case MotionCommand.MouseButton:
                        // The official key handler sets the mode-appropriate button bit and lets the normal
                        // per-frame AgentUpdate carry it (llviewerinput.cpp:942-961); the bit is ephemeral,
                        // so the pulse rides exactly this one update.
                        pulse = request.MouseButtonDown
                            ? (_mouselook ? MouseLookLeftButtonDown : LeftButtonDown)
                            : (_mouselook ? MouseLookLeftButtonUp : LeftButtonUp);
                        SendAgentUpdate(login, movement, false, pulse);
                        request.Completion.TrySetResult();
                        return;
                    case MotionCommand.Move:
                        _heldControls = request.Controls;
                        _controlsExpire = request.Duration is { } duration ? now + duration : null;
                        if ((request.Controls & MovementControls.Up) != 0)
                        {
                            // LLAgent::moveUp(positive) clears the crouch (llagent.cpp:798).
                            _crouched = false;
                        }

                        break;
                    case MotionCommand.Fly:
                        _flying = request.Enabled;
                        if (request.Enabled)
                        {
                            // LLAgent::setFlying clears the crouch (llagent.cpp:931).
                            _crouched = false;
                        }

                        break;
                    case MotionCommand.SetCrouch:
                        // Shift+C (toggle_down): the viewer flips mCrouch and sends one moveUp(-1) on the
                        // press; SendAgentUpdate keeps the down control held while crouched.
                        _crouched = request.CrouchEnabled;
                        SendAgentUpdate(login, movement, false, _crouched ? (uint)MovementControls.Down | FastVertical : 0);
                        request.Completion.TrySetResult();
                        return;
                    case MotionCommand.Run:
                        _running = request.Enabled;
                        UpdateRunMode(login);
                        request.Completion.TrySetResult();
                        return;
                    case MotionCommand.TypingState:
                        // LLAgent::startTyping/stopTyping set AGENT_STATE_TYPING (llagent.cpp:107); our
                        // AgentUpdates are command-driven, so send one now and keep the latched state for
                        // later updates. Preserve any other render-state bits (editing).
                        _renderState = request.TypingEnabled
                            ? (byte)(_renderState | AgentStateTyping)
                            : (byte)(_renderState & ~AgentStateTyping);
                        SendAgentUpdate(login, movement, false);
                        request.Completion.TrySetResult();
                        return;
                    case MotionCommand.UpdateState:
                    {
                        // The official viewer sends at once when the render state or flags change
                        // (send_agent_update, llviewermessage.cpp:3255-3300); an unchanged write sends nothing.
                        var state = (byte)((_renderState & ~request.StateMask) | (request.State & request.StateMask));
                        var flags = (byte)((_agentFlags & ~request.FlagsMask) | (request.Flags & request.FlagsMask));
                        if (state != _renderState || flags != _agentFlags || (request.StateMask == 0xFF && request.FlagsMask == 0xFF))
                        {
                            _renderState = state;
                            _agentFlags = flags;
                            SendAgentUpdate(login, movement, false);
                        }

                        request.Completion.TrySetResult();
                        return;
                    }
                    case MotionCommand.UpdateDrawDistance:
                        _drawDistance = request.DrawDistance;
                        SendAgentUpdate(login, movement, false);
                        request.Completion.TrySetResult();
                        return;
                    case MotionCommand.Sit:
                        _flying = false;
                        ClearHeldControls();
                        pulse = SitOnGround;
                        break;
                    case MotionCommand.Stand:
                        ClearHeldControls();
                        pulse = Stand;
                        break;
                    case MotionCommand.Stop:
                        ClearHeldControls();
                        pulse = Stop;
                        break;
                }

                _repeatNeutral = _heldControls == MovementControls.None;
                SendAgentUpdate(login, movement, false, pulse);
                request.Completion.TrySetResult();
            }

            internal MovementDiagnostics GetDiagnostics()
            {
                var controlsExpire = _controlsExpire is { } expires
                    ? (double?)Math.Max(0, (expires - session.Now).TotalSeconds)
                    : null;
                return new MovementDiagnostics(
                    Interlocked.Read(ref _agentUpdatesSent),
                    Interlocked.Read(ref _teleportSuppressedUpdates),
                    _heldControls,
                    controlsExpire,
                    Crouching,
                    Volatile.Read(ref session._typing) != 0);
            }

            public void Tick(LoginData login, Movement movement, TimeSpan now)
            {
                UpdateApproach();
                UpdateRunMode(login);
                AdvanceHeading(now);
                if (_heldControls != MovementControls.None && _controlsExpire is { } expires && now >= expires)
                {
                    ClearHeldControls();
                    _repeatNeutral = true;
                    SendAgentUpdate(login, movement, false);
                }
                else if (now >= _nextAgentUpdate)
                {
                    _repeatNeutral = false;
                    SendAgentUpdate(login, movement, false);
                }

                TickJumpAnimations(login, movement, now);
            }

            private void ClearHeldControls()
            {
                _heldControls = MovementControls.None;
                _controlsExpire = null;
            }

            private void SendRunMode(LoginData login)
            {
                _runSequence = session._circuit.Send(MessageId.SetAlwaysRun, SimMessages.WalkRun(login.Agent, login.Session, _running), true, false, session.Now);
                _runSent = _running;
            }

            private void UpdateRunMode(LoginData login)
            {
                // Never let a retry of the previous mode race the latest mode.
                if (_runSent != _running && (_runSequence is not uint sequence || session._circuit.IsPending(sequence) == false))
                {
                    SendRunMode(login);
                }
            }

            private void AdvanceHeading(TimeSpan now)
            {
                var end = now;
                if (_controlsExpire is { } expires && now > expires)
                {
                    end = expires;
                }

                var elapsed = end - _headingUpdated;
                _headingUpdated = now;
                if (elapsed > TimeSpan.Zero && _heldControls != MovementControls.None)
                {
                    var angle = (float)elapsed.TotalSeconds * (MathF.PI / 2);
                    _yaw = MathF.IEEERemainder(_yaw + angle * Volatile.Read(ref _yawRate) * Axis(MovementControls.TurnLeft, MovementControls.TurnRight), 2 * MathF.PI);
                    _pitch = Math.Clamp(_pitch + angle * Volatile.Read(ref _pitchRate) * Axis(MovementControls.LookUp, MovementControls.LookDown), -1.5f, 1.5f);
                }

                PublishHeading();
            }

            /// <summary>Viewer parity: every sit response clears flying, including unsolicited script approvals.</summary>
            public void ClearFlying(LoginData login, Movement movement)
            {
                if (_flying == false)
                {
                    return;
                }

                _flying = false;
                _repeatNeutral = true;
                SendAgentUpdate(login, movement, false);
            }

            /// <summary>
            /// Only user movement ends an autopilot: movement and turn keys reset the view, which calls
            /// stopAutoPilot(true) (llagent.cpp:676-701, llagentcamera.cpp:296-299), and so do the stop key
            /// (llviewerinput.cpp:703) and a new sit or stand. Background state the viewer sends while the avatar walks
            /// (render state, draw distance, away, crouch, typing, mouselook look and mouse buttons) leaves it running.
            /// Cancelling on those stopped every viewer sit approach before it moved.
            /// </summary>
            internal static bool CancelsApproach(MotionCommand command) => command is MotionCommand.Move
                or MotionCommand.Stop
                or MotionCommand.Fly
                or MotionCommand.Sit
                or MotionCommand.Stand
                or MotionCommand.Approach
                or MotionCommand.TurnTo
                or MotionCommand.Yaw;

            public void PrepareLocalTeleport(LoginData login, Movement movement)
            {
                CancelApproach();
                ClearHeldControls();
                _repeatNeutral = true;
                SendAgentUpdate(login, movement, false, Stop);
            }

            public void ApplyLocalTeleport(LoginData login, Movement movement, Vector3 lookAt, uint flags)
            {
                const uint TeleportFlying = 1 << 13;
                _flying = (flags & TeleportFlying) != 0;
                _yaw = MathF.Atan2(lookAt.Y, lookAt.X);
                _pitch = MathF.Atan2(lookAt.Z, new Vector2(lookAt.X, lookAt.Y).Length());
                _headingUpdated = session.Now;
                ClearHeldControls();
                SendAgentUpdate(login, movement, true);
            }

            private int Axis(MovementControls positive, MovementControls negative)
            {
                return (_heldControls.HasFlag(positive) ? 1 : 0) - (_heldControls.HasFlag(negative) ? 1 : 0);
            }

            private void SendAgentUpdate(LoginData login, Movement movement, bool reliable, uint pulse = 0)
            {
                PublishHeading();

                // The viewer suppresses AgentUpdate while a teleport is MOVING; the next update after arrival
                // re-asserts the real position and controls.
                if (Volatile.Read(ref session._teleportPending) != 0 || session._teleportMoving == true)
                {
                    Interlocked.Increment(ref _teleportSuppressedUpdates);
                    return;
                }

                var controls = (uint)_heldControls | pulse;
                if ((_heldControls & (MovementControls.Forward | MovementControls.Backward)) != 0 && (_approach is null || _slowApproach == false))
                {
                    controls |= FastForward;
                }

                if ((_heldControls & (MovementControls.StrafeLeft | MovementControls.StrafeRight)) != 0)
                {
                    controls |= FastStrafe;
                }

                if ((_heldControls & (MovementControls.Up | MovementControls.Down)) != 0)
                {
                    controls |= FastVertical;
                }

                if (_flying == true)
                {
                    controls |= Fly;
                }

                if (_mouselook == true)
                {
                    controls |= MouseLookControl;
                }

                if (_crouched && _flying == false)
                {
                    // LLAgent::isCrouching drives the viewer's per-frame moveUp(-1): the up-negative
                    // control (with FAST_UP, as moveUp sets it) stays asserted while crouched
                    // (llappviewer.cpp:1549-1552, llagent.cpp:787-800).
                    controls |= (uint)MovementControls.Down | FastVertical;
                }

                if (_away == true)
                {
                    controls |= AwayControl;
                }

                // Flight follows the horizontal heading. The simulator applies the camera pitch to
                // AT_POS/AT_NEG while flying, which makes forward/back move mostly vertically when
                // the last look direction was pitched up or down. Up/Down are the flight altitude
                // controls in this viewer, so keep the flight movement axes level.
                var movementPitch = _flying == true ? 0f : _pitch;
                var forward = new Vector3(
                    MathF.Cos(_yaw) * MathF.Cos(movementPitch),
                    MathF.Sin(_yaw) * MathF.Cos(movementPitch),
                    MathF.Sin(movementPitch));

                // LLAgent::getHeadRotation (llagent.cpp:3270): outside mouselook the head rotation is the
                // body rotation, which the writer fills from the yaw; in mouselook it is the camera basis
                // (look/left/up), so head-attached objects aim with the view even while the body stays
                // upright. Only the pitch is taken from the look direction, not the level-flight override.
                Quaternion? headRotation = null;
                if (_mouselook == true)
                {
                    var look = new Vector3(
                        MathF.Cos(_yaw) * MathF.Cos(_pitch),
                        MathF.Sin(_yaw) * MathF.Cos(_pitch),
                        MathF.Sin(_pitch));
                    if (look.LengthSquared() > 0.000001f)
                    {
                        look = Vector3.Normalize(look);
                        var cameraLeft = Vector3.Cross(Vector3.UnitZ, look);
                        if (cameraLeft.LengthSquared() > 0.000001f)
                        {
                            cameraLeft = Vector3.Normalize(cameraLeft);
                            var cameraUp = Vector3.Cross(look, cameraLeft);
                            var basis = new Matrix4x4(
                                look.X, look.Y, look.Z, 0,
                                cameraLeft.X, cameraLeft.Y, cameraLeft.Z, 0,
                                cameraUp.X, cameraUp.Y, cameraUp.Z, 0,
                                0, 0, 0, 1);
                            headRotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(basis));
                        }
                    }
                }
                var now = session.Now;
                if (_flying == false && (_heldControls & MovementControls.Up) != 0)
                {
                    _lastGroundJumpInput = now;
                }

                var position = session._avatarPosition ?? movement.Position;
                // AgentUpdate.CameraCenter is the viewer's camera, not the avatar: the Avalonia viewer and
                // live checks set Camera.CenterOffset to report a real third-person camera.
                var cameraCenter = position + session.CameraCenterOffset;
                session._circuit.Send(MessageId.AgentUpdate, SimMessages.Update(login.Agent, login.Session, cameraCenter, forward, controls, _renderState, CurrentAgentFlags, _drawDistance, headRotation), reliable, true, now);
                Interlocked.Increment(ref _agentUpdatesSent);
                // A latched crouch is a live movement input like a held key: keep asserting it at the
                // tick rate instead of dropping to the 1 s idle heartbeat (the official resends it every frame).
                var active = _heldControls != MovementControls.None
                    || _repeatNeutral
                    || (_crouched && _flying == false);
                _nextAgentUpdate = now + (active ? s_tickInterval : TimeSpan.FromSeconds(1));
            }
        }

        internal MovementDiagnostics GetMovementDiagnostics()
        {
            return _motion.GetDiagnostics();
        }

        /// <summary>True while the latched crouch is active and the avatar is not flying.</summary>
        internal bool Crouching => _motion.Crouching;
    }
}
