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


    internal enum MotionCommand
    {
        Move,
        Stop,
        Run,
        Fly,
        Sit,
        Stand,
        Approach,
        ReleaseApproach,
        TurnTo,
        SetLook,
        Yaw,
        TypingState,
        SetMouselook,
        SetAway,
        SetCrouch,
        MouseButton,
        UpdateState,
        UpdateDrawDistance,
    }
}
