using System.Numerics;

namespace LibFopSLop.Client
{
    [Flags]
    public enum MovementControls : uint
    {
        None = 0,
        Forward = 1 << 0,
        Backward = 1 << 1,
        StrafeLeft = 1 << 2,
        StrafeRight = 1 << 3,
        Up = 1 << 4,
        Down = 1 << 5,
        LookUp = 1 << 6,
        LookDown = 1 << 7,
        TurnLeft = 1 << 8,
        TurnRight = 1 << 9,
        NudgeForward = 1 << 19,
        NudgeBackward = 1 << 20,
        NudgeLeft = 1 << 21,
        NudgeRight = 1 << 22,
    }

    /// <summary>The simulator's latest unparented self-avatar position, in region-local meters.</summary>
    public sealed record AvatarPositionEvent(ulong RegionHandle, Vector3 Position) : ClientEvent;

    /// <summary>Outcome of the optional simulator hover-height initialization.</summary>
    public sealed record AvatarHoverInitializationEvent(bool Applied, string? FailureCode = null) : ClientEvent;

    public enum AvatarJumpPhase
    {
        Inactive,
        Preparing,
        Airborne,
        Landing,
    }

    /// <summary>A change in the simulator's signaled built-in jump animations, not a local physics prediction.</summary>
    public sealed record AvatarJumpPhaseEvent(AvatarJumpPhase Phase) : ClientEvent;

    public sealed partial class SecondLifeClient
    {
        /// <summary>Replaces the current movement input. Hold Up to jump or ascend, and Down to crouch or descend. Input expires automatically.</summary>
        public Task SetMovementAsync(MovementControls controls, TimeSpan duration, CancellationToken cancellationToken = default)
        {
            const MovementControls known = MovementControls.Forward | MovementControls.Backward | MovementControls.StrafeLeft | MovementControls.StrafeRight
                | MovementControls.Up | MovementControls.Down | MovementControls.LookUp | MovementControls.LookDown | MovementControls.TurnLeft | MovementControls.TurnRight
                | MovementControls.NudgeForward | MovementControls.NudgeBackward | MovementControls.NudgeLeft | MovementControls.NudgeRight;
            if ((controls & ~known) != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(controls));
            }

            if (duration < TimeSpan.FromMilliseconds(100) || duration > TimeSpan.FromSeconds(5))
            {
                throw new ArgumentOutOfRangeException(nameof(duration), "Use a movement hold between 100 milliseconds and five seconds.");
            }

            return GetConnectedSession().QueueMotionAsync(MotionCommand.Move, controls, duration, false, cancellationToken);
        }

        /// <summary>Replaces the current input with a short upward press. Jumps on land or briefly ascends in flight without changing flight mode.</summary>
        public Task JumpAsync(CancellationToken cancellationToken = default) => SetMovementAsync(MovementControls.Up, TimeSpan.FromMilliseconds(200), cancellationToken);

        /// <summary>Clears held input and sends the simulator's stop control without changing flight mode.</summary>
        public Task StopMovementAsync(CancellationToken cancellationToken = default) => QueueMotionAsync(MotionCommand.Stop, false, cancellationToken);

        public Task SetRunningAsync(bool running, CancellationToken cancellationToken = default) => QueueMotionAsync(MotionCommand.Run, running, cancellationToken);

        public Task SetFlyingAsync(bool flying, CancellationToken cancellationToken = default) => QueueMotionAsync(MotionCommand.Fly, flying, cancellationToken);

        public Task SitOnGroundAsync(CancellationToken cancellationToken = default) => QueueMotionAsync(MotionCommand.Sit, false, cancellationToken);

        public Task StandUpAsync(CancellationToken cancellationToken = default) => QueueMotionAsync(MotionCommand.Stand, false, cancellationToken);

        private Task QueueMotionAsync(MotionCommand command, bool enabled, CancellationToken token) =>
            GetConnectedSession().QueueMotionAsync(command, MovementControls.None, TimeSpan.Zero, enabled, token);
    }

    internal enum MotionCommand
    {
        Move,
        Stop,
        Run,
        Fly,
        Sit,
        Stand,
    }
}
