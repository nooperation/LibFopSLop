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
            private static readonly Guid s_busyAnimation = new("efcf670c-2d18-8128-973a-034ebc806b67");

            // Only the queue count is shared across callers and the session actor.
            private int _queuedMotion;

            private MovementControls _heldControls;
            private bool _flying;
            private long _agentUpdatesSent;
            private long _teleportSuppressedUpdates;

            public bool Flying => _flying;
            public Vector3 Heading => new(
                MathF.Cos(_pitch) * MathF.Cos(_yaw),
                MathF.Cos(_pitch) * MathF.Sin(_yaw),
                MathF.Sin(_pitch));

            /// <summary>RenderFarClip equivalent sent as AgentUpdate.Far; the viewer default is 256 m.</summary>
            public float DrawDistance => _drawDistance;
            private float _drawDistance = 256f;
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
            private uint? _runSequence;

            public void InitializeAvatar(LoginData login, Movement movement)
            {
                session._circuit.Send(MessageId.AgentThrottle, SimMessages.Throttle(login.CircuitCode, login.Agent, login.Session), true, true, session.Now);
                session._circuit.Send(MessageId.AgentHeightWidth, SimMessages.Viewport(login.CircuitCode, login.Agent, login.Session), true, false, session.Now);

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

            public Task SetRenderStateAsync(byte state, byte flags, CancellationToken token)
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
                    Flags = flags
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

                if (session._inbox.Writer.TryWrite(request) == false)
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
                if (request.Command != MotionCommand.Run)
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
                    case MotionCommand.Move:
                        _heldControls = request.Controls;
                        _controlsExpire = request.Duration is { } duration ? now + duration : null;
                        break;
                    case MotionCommand.Fly:
                        _flying = request.Enabled;
                        break;
                    case MotionCommand.Run:
                        _running = request.Enabled;
                        UpdateRunMode(login);
                        request.Completion.TrySetResult();
                        return;
                    case MotionCommand.UpdateState:
                        _renderState = request.State;
                        _agentFlags = request.Flags;
                        SendAgentUpdate(login, movement, false);
                        request.Completion.TrySetResult();
                        return;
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
                    controlsExpire);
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
                if (elapsed <= TimeSpan.Zero || _heldControls == MovementControls.None)
                {
                    return;
                }

                var angle = (float)elapsed.TotalSeconds * (MathF.PI / 2);
                _yaw = MathF.IEEERemainder(_yaw + angle * Axis(MovementControls.TurnLeft, MovementControls.TurnRight), 2 * MathF.PI);
                _pitch = Math.Clamp(_pitch + angle * Axis(MovementControls.LookUp, MovementControls.LookDown), -1.5f, 1.5f);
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

                // Flight follows the horizontal heading. The simulator applies the camera pitch to
                // AT_POS/AT_NEG while flying, which makes forward/back move mostly vertically when
                // the last look direction was pitched up or down. Up/Down are the flight altitude
                // controls in this viewer, so keep the flight movement axes level.
                var movementPitch = _flying == true ? 0f : _pitch;
                var forward = new Vector3(
                    MathF.Cos(_yaw) * MathF.Cos(movementPitch),
                    MathF.Sin(_yaw) * MathF.Cos(movementPitch),
                    MathF.Sin(movementPitch));
                var now = session.Now;
                if (_flying == false && (_heldControls & MovementControls.Up) != 0)
                {
                    _lastGroundJumpInput = now;
                }

                var position = session._avatarPosition ?? movement.Position;
                session._circuit.Send(MessageId.AgentUpdate, SimMessages.Update(login.Agent, login.Session, position, forward, controls, _renderState, _agentFlags, _drawDistance), reliable, true, now);
                Interlocked.Increment(ref _agentUpdatesSent);
                var active = _heldControls != MovementControls.None || _repeatNeutral;
                _nextAgentUpdate = now + (active ? s_tickInterval : TimeSpan.FromSeconds(1));
            }
        }

        internal MovementDiagnostics GetMovementDiagnostics()
        {
            return _motion.GetDiagnostics();
        }
    }
}
