using System.Numerics;
using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private const uint FastForward = 1 << 10;
        private const uint FastStrafe = 1 << 11;
        private const uint FastVertical = 1 << 12;
        private const uint Fly = 1 << 13;
        private const uint Stop = 1 << 14;
        private const uint Stand = 1 << 16;
        private const uint SitOnGround = 1 << 17;
        private static readonly Guid s_busyAnimation = new("efcf670c-2d18-8128-973a-034ebc806b67");

        private MovementControls _heldControls;
        private bool _flying;
        private bool _repeatNeutral;
        private TimeSpan _controlsExpire;
        private TimeSpan _headingUpdated;
        private float _yaw;
        private float _pitch;
        private int _queuedMotion;
        private bool _running;
        private bool _runSent;
        private uint? _runSequence;
        private uint _avatarLocalId;
        private uint _avatarParentId;
        private uint? _avatarSequence;
        private Vector3? _avatarPosition;

        private void InitializeAvatar(LoginData login, Movement movement)
        {
            _circuit.Send(MessageId.AgentThrottle, SimMessages.Throttle(login.CircuitCode, login.Agent, login.Session), true, true, Now);
            _circuit.Send(MessageId.AgentHeightWidth, SimMessages.Viewport(login.CircuitCode, login.Agent, login.Session), true, false, Now);

            var look = movement.LookAt;
            _yaw = MathF.Atan2(look.Y, look.X);
            _pitch = MathF.Atan2(look.Z, new Vector2(look.X, look.Y).Length());
            _headingUpdated = Now;
            SendAgentUpdate(login, movement, true);
            _circuit.Send(MessageId.AgentAnimation, SimMessages.StopAnimation(login.Agent, login.Session, s_busyAnimation), true, false, Now);
            SendRunMode(login);
        }

        private async Task InitializeHoverHeightAsync(GridHttp http, RegionContext context)
        {
            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["hover_height"] = new LlsdXml.Scalar<double>(0),
            })));

            AvatarHoverInitializationEvent outcome;
            try
            {
                await http.SendCapabilityAsync(context.Grants, "AgentPreferences", HttpMethod.Post, context.Token, body, "application/llsd+xml").ConfigureAwait(false);
                outcome = new AvatarHoverInitializationEvent(true);
            }
            catch (OperationCanceledException) when (context.Token.IsCancellationRequested)
            {
                return;
            }
            catch (GridException error)
            {
                outcome = new AvatarHoverInitializationEvent(false, error.Code.ToString());
            }

            _inbox.Writer.TryWrite(new HoverInitialized(outcome));
        }

        public Task QueueMotionAsync(MotionCommand command, MovementControls controls, TimeSpan duration, bool enabled, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (Interlocked.Increment(ref _queuedMotion) > 8)
            {
                Interlocked.Decrement(ref _queuedMotion);
                throw new InvalidOperationException("The movement queue is full.");
            }

            var request = new ChangeMotion(command, controls, duration, enabled, token, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
            if (_inbox.Writer.TryWrite(request) == false)
            {
                Interlocked.Decrement(ref _queuedMotion);
                throw new InvalidOperationException("The session has closed.");
            }

            return request.Completion.Task.WaitAsync(token);
        }

        private void HandleMotion(ChangeMotion request)
        {
            Interlocked.Decrement(ref _queuedMotion);
            if (request.Token.IsCancellationRequested == true)
            {
                request.Completion.TrySetCanceled(request.Token);
                return;
            }

            if (_ready == false || _closing == true || _login is not { } login || _movement is not { } movement)
            {
                request.Completion.TrySetException(new InvalidOperationException("Movement requires a ready session."));
                return;
            }

            var now = Now;
            AdvanceHeading(now);
            uint pulse = 0;
            switch (request.Command)
            {
                case MotionCommand.Move:
                    _heldControls = request.Controls;
                    _controlsExpire = now + request.Duration;
                    break;
                case MotionCommand.Fly:
                    _flying = request.Enabled;
                    break;
                case MotionCommand.Run:
                    _running = request.Enabled;
                    UpdateRunMode(login);
                    request.Completion.TrySetResult();
                    return;
                case MotionCommand.Sit:
                    _flying = false;
                    _heldControls = MovementControls.None;
                    pulse = SitOnGround;
                    break;
                case MotionCommand.Stand:
                    _heldControls = MovementControls.None;
                    pulse = Stand;
                    break;
                case MotionCommand.Stop:
                    _heldControls = MovementControls.None;
                    pulse = Stop;
                    break;
            }

            _repeatNeutral = _heldControls == MovementControls.None;
            SendAgentUpdate(login, movement, false, pulse);
            request.Completion.TrySetResult();
        }

        private void SendRunMode(LoginData login)
        {
            _runSequence = _circuit.Send(MessageId.SetAlwaysRun, SimMessages.WalkRun(login.Agent, login.Session, _running), true, false, Now);
            _runSent = _running;
        }

        private void UpdateRunMode(LoginData login)
        {
            // Never let a retry of the previous mode race the latest mode.
            if (_runSent != _running && (_runSequence is not uint sequence || _circuit.IsPending(sequence) == false))
            {
                SendRunMode(login);
            }
        }

        private void TickMotion(LoginData login, Movement movement, TimeSpan now)
        {
            UpdateRunMode(login);
            AdvanceHeading(now);
            if (_heldControls != MovementControls.None && now >= _controlsExpire)
            {
                _heldControls = MovementControls.None;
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

        private void AdvanceHeading(TimeSpan now)
        {
            var elapsed = now - _headingUpdated;
            if (now > _controlsExpire)
            {
                elapsed = _controlsExpire - _headingUpdated;
            }

            _headingUpdated = now;
            if (elapsed <= TimeSpan.Zero || _heldControls == MovementControls.None)
            {
                return;
            }

            var angle = (float)elapsed.TotalSeconds * (MathF.PI / 2);
            _yaw = MathF.IEEERemainder(_yaw + angle * Axis(MovementControls.TurnLeft, MovementControls.TurnRight), 2 * MathF.PI);
            _pitch = Math.Clamp(_pitch + angle * Axis(MovementControls.LookUp, MovementControls.LookDown), -1.5f, 1.5f);
        }

        private int Axis(MovementControls positive, MovementControls negative)
        {
            return (_heldControls.HasFlag(positive) ? 1 : 0) - (_heldControls.HasFlag(negative) ? 1 : 0);
        }

        private void SendAgentUpdate(LoginData login, Movement movement, bool reliable, uint pulse = 0)
        {
            var controls = (uint)_heldControls | pulse;
            if ((_heldControls & (MovementControls.Forward | MovementControls.Backward)) != 0)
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

            var forward = new Vector3(MathF.Cos(_yaw) * MathF.Cos(_pitch), MathF.Sin(_yaw) * MathF.Cos(_pitch), MathF.Sin(_pitch));
            var now = Now;
            if (_flying == false && (_heldControls & MovementControls.Up) != 0)
            {
                _lastGroundJumpInput = now;
            }

            _circuit.Send(MessageId.AgentUpdate, SimMessages.Update(login.Agent, login.Session, _avatarPosition ?? movement.Position, forward, controls), reliable, true, now);
            var active = _heldControls != MovementControls.None || _repeatNeutral;
            _nextAgentUpdate = now + (active ? s_tickInterval : TimeSpan.FromSeconds(1));
        }

        private void ObserveAvatar(Packet packet, LoginData login)
        {
            if (_avatarSequence is uint previous && unchecked((int)(packet.Sequence - previous)) <= 0)
            {
                return;
            }

            if (packet.Message == MessageId.ObjectUpdate && SimMessages.TryReadSelfTransform(packet.Body, login.RegionHandle, login.Agent, out var avatar))
            {
                _avatarLocalId = avatar.LocalId;
                StartOutfitIfAvatarObserved();
                _avatarParentId = avatar.ParentId;
                _avatarSequence = packet.Sequence;
                if (avatar.ParentId == 0)
                {
                    UpdateAvatarPosition(login.RegionHandle, avatar.Position);
                }
            }
            else if (packet.Message == MessageId.ImprovedTerseObjectUpdate
                && _avatarParentId == 0
                && SimMessages.TryReadSelfTersePosition(packet.Body, login.RegionHandle, _avatarLocalId, out var position))
            {
                _avatarSequence = packet.Sequence;
                UpdateAvatarPosition(login.RegionHandle, position);
            }
        }

        private void UpdateAvatarPosition(ulong region, Vector3 position)
        {
            if (_avatarPosition != position)
            {
                _avatarPosition = position;
                if (_ready == true)
                {
                    _events.TryWrite(new AvatarPositionEvent(region, position));
                }
            }
        }

        private sealed record ChangeMotion(MotionCommand Command, MovementControls Controls, TimeSpan Duration, bool Enabled, CancellationToken Token, TaskCompletionSource Completion) : Input;
        private sealed record HoverInitialized(AvatarHoverInitializationEvent Outcome) : Input;
    }
}
