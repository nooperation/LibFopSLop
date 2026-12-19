using System.Numerics;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private sealed partial class MovementController
        {
            private const float SitApproachDistance = 0.5f;
            // A person is not a fixed seat; stopping a little short avoids orbiting a moving target.
            private const float WalkApproachDistance = 1.5f;
            private ChangeMotion? _approach;
            private bool _slowApproach;

            /// <summary>
            /// Walks to a sit spot. The target is in the frame of <paramref name="targetRegionHandle"/> (the seat's
            /// region; 0 = the agent's region) and is re-based every tick, so a seat across a border stays put when the
            /// walk crosses it.
            /// </summary>
            public Task QueueApproachAsync(Vector3 target, Quaternion rotation, IReadOnlyCollection<uint> seatLocalIds, CancellationToken token, ulong targetRegionHandle = 0)
            {
                var request = new ChangeMotion(MotionCommand.Approach, MovementControls.None, null, false, token, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
                {
                    Target = target,
                    TargetRotation = rotation,
                    SeatLocalIds = seatLocalIds.ToHashSet(),
                    TargetRegionHandle = targetRegionHandle,
                };
                return QueueMotionRequest(request);
            }

            /// <summary>Turns the avatar to face a horizontal direction and sends one AgentUpdate.</summary>
            public Task QueueTurnToAsync(Vector3 direction, CancellationToken token)
            {
                var request = new ChangeMotion(MotionCommand.TurnTo, MovementControls.None, null, false, token, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
                {
                    Target = direction,
                };
                return QueueMotionRequest(request);
            }

            /// <summary>
            /// Sets the avatar's body rotation (yaw) and look pitch, as mouselook does every time the mouse
            /// moves, and sends one AgentUpdate so the simulator and nearby viewers see the new facing.
            /// </summary>
            public Task QueueSetLookAsync(float yaw, float pitch, CancellationToken token)
            {
                var request = new ChangeMotion(MotionCommand.SetLook, MovementControls.None, null, false, token, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
                {
                    LookYaw = yaw,
                    LookPitch = pitch,
                };
                return QueueMotionRequest(request);
            }

            /// <summary>
            /// Turns the agent's body by a yaw delta without changing pitch, matching LLAgent::yaw
            /// (llagent.cpp:1524-1530): a script holding either yaw control blocks it.
            /// </summary>
            public Task QueueYawAsync(float deltaYaw, CancellationToken token)
            {
                var request = new ChangeMotion(MotionCommand.Yaw, MovementControls.None, null, false, token, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
                {
                    YawDelta = deltaYaw,
                };
                return QueueMotionRequest(request);
            }

            /// <summary>
            /// Sets or clears AGENT_STATE_TYPING (LLAgent::startTyping/stopTyping) and sends one
            /// AgentUpdate from the session loop so the simulator and nearby scripts see it immediately.
            /// </summary>
            public Task QueueTypingStateAsync(bool typing, CancellationToken token)
            {
                var request = new ChangeMotion(MotionCommand.TypingState, MovementControls.None, null, false, token, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
                {
                    TypingEnabled = typing,
                };
                return QueueMotionRequest(request);
            }

            /// <summary>
            /// Sets or clears the AgentUpdate MOUSELOOK control flag (AGENT_CONTROL_MOUSELOOK), which the
            /// official viewer maintains while in first person, and sends one AgentUpdate.
            /// </summary>
            public Task QueueSetMouselookAsync(bool enabled, CancellationToken token)
            {
                var request = new ChangeMotion(MotionCommand.SetMouselook, MovementControls.None, null, false, token, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
                {
                    MouseLookEnabled = enabled,
                };
                return QueueMotionRequest(request);
            }

            /// <summary>
            /// Sets or clears the AgentUpdate AWAY control flag (AGENT_CONTROL_AWAY), the viewer's idle
            /// AFK state, and sends one AgentUpdate.
            /// </summary>
            public Task QueueSetAwayAsync(bool enabled, CancellationToken token)
            {
                var request = new ChangeMotion(MotionCommand.SetAway, MovementControls.None, null, false, token, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
                {
                    AwayEnabled = enabled,
                };
                return QueueMotionRequest(request);
            }

            /// <summary>
            /// Sends one AgentUpdate carrying the script-grabbed left button control: ML_LBUTTON_* in
            /// mouselook, LBUTTON_* otherwise. The viewer sets the bit on the key event and clears every
            /// ephemeral control after that frame's update (llviewerinput.cpp:931-967,
            /// llappviewer.cpp:5470-5477), so one update is the whole click edge.
            /// </summary>
            public Task QueueSetMouseButtonAsync(bool down, CancellationToken token)
            {
                var request = new ChangeMotion(MotionCommand.MouseButton, MovementControls.None, null, false, token, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
                {
                    MouseButtonDown = down,
                };
                return QueueMotionRequest(request);
            }

            /// <summary>
            /// Latches the crouch: the viewer's Shift+C sends one down pulse and then holds the up-negative
            /// control every frame until a jump or flight clears it (llviewerinput.cpp:124-137,
            /// llappviewer.cpp:1549-1552).
            /// </summary>
            public Task QueueSetCrouchAsync(bool enabled, CancellationToken token)
            {
                var request = new ChangeMotion(MotionCommand.SetCrouch, MovementControls.None, null, false, token, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
                {
                    CrouchEnabled = enabled,
                };
                return QueueMotionRequest(request);
            }

            /// <summary>
            /// Walks in a straight line toward a grid-global point. The target is converted into the
            /// current region's frame every tick, so a border crossing keeps the same destination.
            /// </summary>
            public Task QueueWalkToAsync(Vector3 globalTarget, CancellationToken token)
            {
                var request = new ChangeMotion(MotionCommand.Approach, MovementControls.None, null, false, token, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
                {
                    Target = globalTarget,
                    GlobalTarget = true,
                };
                return QueueMotionRequest(request);
            }

            /// <summary>The offset from <paramref name="to"/>'s origin to <paramref name="from"/>'s (region handles are global metres).</summary>
            internal static Vector3 RegionOffset(ulong from, ulong to)
            {
                return new Vector3(
                    (float)((double)((from >> 32) & 0xFFFF_FFFF) - (double)((to >> 32) & 0xFFFF_FFFF)),
                    (float)((double)(from & 0xFFFF_FFFF) - (double)(to & 0xFFFF_FFFF)),
                    0f);
            }

            public Task ReleaseApproachAsync(CancellationToken owner, CancellationToken token)
            {
                var request = new ChangeMotion(MotionCommand.ReleaseApproach, MovementControls.None, null, false, token, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
                {
                    ApproachOwner = owner,
                };
                return QueueMotionRequest(request);
            }

            private void BeginApproach(ChangeMotion request)
            {
                _approach = request;
                ClearHeldControls();
                UpdateApproach();
            }

            public void CancelApproach()
            {
                if (_approach is { } request)
                {
                    _approach = null;
                    ClearHeldControls();
                    if (request.Token.IsCancellationRequested == true)
                    {
                        request.Completion.TrySetCanceled(request.Token);
                    }
                    else
                    {
                        request.Completion.TrySetException(new AvatarSeatingException("SitApproachInterrupted"));
                    }
                }
            }

            private void UpdateApproach()
            {
                if (_approach is not { } request)
                {
                    return;
                }

                if (request.Token.IsCancellationRequested == true)
                {
                    CancelApproach();
                    _repeatNeutral = true;
                    _nextAgentUpdate = TimeSpan.Zero;
                    return;
                }

                if (request.SeatLocalIds.Contains(session._avatarParentId))
                {
                    _approach = null;
                    ClearHeldControls();
                    request.Completion.TrySetResult();
                    return;
                }

                if (session._avatarParentId != 0)
                {
                    _approach = null;
                    ClearHeldControls();
                    request.Completion.TrySetException(new AvatarSeatingException("SitApproachRequiresObservedStandingAvatar"));
                    return;
                }

                if (session._avatarPosition is not { } position)
                {
                    if (request.GlobalTarget)
                    {
                        // A region crossing briefly removes the observed position; keep walking when it returns.
                        return;
                    }

                    _approach = null;
                    ClearHeldControls();
                    request.Completion.TrySetException(new AvatarSeatingException("SitApproachRequiresObservedStandingAvatar"));
                    return;
                }

                var target = request.Target;
                if (request.GlobalTarget)
                {
                    var handle = session._login?.RegionHandle ?? 0;
                    if (handle == 0)
                    {
                        _approach = null;
                        ClearHeldControls();
                        request.Completion.TrySetException(new AvatarSeatingException("WalkToRequiresReadySession"));
                        return;
                    }

                    var originX = (double)((handle >> 32) & 0xFFFF_FFFF);
                    var originY = (double)(handle & 0xFFFF_FFFF);
                    target = new Vector3(
                        (float)(request.Target.X - originX),
                        (float)(request.Target.Y - originY),
                        request.Target.Z);
                }
                else if (request.TargetRegionHandle != 0
                    && session._login?.RegionHandle is { } agentRegion and not 0
                    && agentRegion != request.TargetRegionHandle)
                {
                    target += RegionOffset(request.TargetRegionHandle, agentRegion);
                }

                var direction = target - position;
                var arrived = request.GlobalTarget
                    ? new Vector2(direction.X, direction.Y).LengthSquared() < WalkApproachDistance * WalkApproachDistance
                    : direction.LengthSquared() < SitApproachDistance * SitApproachDistance;
                if (arrived == true)
                {
                    if (request.GlobalTarget == false)
                    {
                        var facing = Vector3.Transform(Vector3.UnitX, request.TargetRotation);
                        _yaw = MathF.Atan2(facing.Y, facing.X);
                    }

                    _approach = null;
                    ClearHeldControls();
                    _repeatNeutral = true;
                    _nextAgentUpdate = TimeSpan.Zero;
                    request.Completion.TrySetResult();
                    return;
                }

                _yaw = MathF.Atan2(direction.Y, direction.X);
                _pitch = 0;
                _slowApproach = direction.LengthSquared() <= 9;
                _heldControls = MovementControls.Forward;
            }
        }
    }
}
