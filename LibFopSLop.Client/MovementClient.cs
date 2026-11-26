namespace LibFopSLop.Client
{
    public sealed class MovementClient
    {
        private readonly SecondLifeClient _client;

        internal MovementClient(SecondLifeClient client)
        {
            _client = client;
        }

        private ClientSession GetConnectedSession()
        {
            return _client.GetConnectedSession();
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

        public Task SetRunningAsync(bool running, CancellationToken cancellationToken = default)
        {
            return QueueMotionAsync(MotionCommand.Run, running, cancellationToken);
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

        private Task QueueMotionAsync(MotionCommand command, bool enabled, CancellationToken token)
        {
            return GetConnectedSession().QueueMotionAsync(command, MovementControls.None, TimeSpan.Zero, enabled, token);
        }
    }
}
