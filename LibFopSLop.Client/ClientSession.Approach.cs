using System.Numerics;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private sealed partial class MovementController
        {
            private const float SitApproachDistance = 0.5f;
            private ChangeMotion? _approach;
            private bool _slowApproach;

            public Task QueueApproachAsync(Vector3 target, Quaternion rotation, IReadOnlyCollection<uint> seatLocalIds, CancellationToken token)
            {
                var request = new ChangeMotion(MotionCommand.Approach, MovementControls.None, null, false, token,
                    new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
                {
                    Target = target,
                    TargetRotation = rotation,
                    SeatLocalIds = seatLocalIds.ToHashSet(),
                };
                return QueueMotionRequest(request);
            }

            public Task ReleaseApproachAsync(CancellationToken owner, CancellationToken token)
            {
                var request = new ChangeMotion(MotionCommand.ReleaseApproach, MovementControls.None, null, false, token,
                    new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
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

                if (session._avatarParentId != 0 || session._avatarPosition is not { } position)
                {
                    _approach = null;
                    ClearHeldControls();
                    request.Completion.TrySetException(new AvatarSeatingException("SitApproachRequiresObservedStandingAvatar"));
                    return;
                }

                var direction = request.Target - position;
                if (direction.LengthSquared() < SitApproachDistance * SitApproachDistance)
                {
                    var facing = Vector3.Transform(Vector3.UnitX, request.TargetRotation);
                    _yaw = MathF.Atan2(facing.Y, facing.X);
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
