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

            public Task QueueApproachAsync(Vector3 target, Quaternion rotation, IReadOnlyCollection<uint> seatLocalIds, CancellationToken token)
            {
                var request = new ChangeMotion(MotionCommand.Approach, MovementControls.None, null, false, token, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
                {
                    Target = target,
                    TargetRotation = rotation,
                    SeatLocalIds = seatLocalIds.ToHashSet(),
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
