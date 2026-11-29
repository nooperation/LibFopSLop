using System.Numerics;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record AvatarSitResponseEvent(
        Guid ObjectId,
        bool AutoPilot,
        Vector3 Position,
        Quaternion Rotation,
        Vector3 CameraEye,
        Vector3 CameraAt,
        bool ForceMouselook) : ClientEvent;

    public sealed record AvatarSeatedEvent(Guid ObjectId, SceneEntity Avatar) : ClientEvent;
    public sealed record AvatarSitApproachReachedEvent(Guid ObjectId, Vector3 Target) : ClientEvent;

    public sealed record AvatarSeatingUnconfirmedEvent(Guid ObjectId, string Code) : ClientEvent;

    public sealed class AvatarSeatingException : Exception
    {
        public AvatarSeatingException(string code) : base(code)
        {
            Code = code;
        }

        public string Code { get; }
    }

    internal sealed partial class ClientSession
    {
        private readonly SemaphoreSlim _seatRequests = new(1, 1);

        public async Task<SceneEntity> SitOnObjectAsync(
            Guid objectId,
            Vector3 offset,
            Func<EventSubscription<AvatarSitResponseEvent>> subscribeApprovals,
            Func<EventSubscription<AvatarChangedEvent>> subscribeAvatars,
            CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _seatRequests.WaitAsync(regionStop.Token).ConfigureAwait(false);
            try
            {
                var state = await Objects.GetStateAsync(objectId, regionStop.Token).ConfigureAwait(false);
                using var approvals = subscribeApprovals();
                using var avatars = subscribeAvatars();
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
                var approval = ReadSitApprovalAsync(approvals, objectId, stop.Token);
                var seated = ReadSeatedAvatarAsync(avatars, _login!.Agent, state.LocalId, stop.Token);
                try
                {
                    await QueueMotionAsync(MotionCommand.Stop, MovementControls.None, TimeSpan.Zero, false, stop.Token).ConfigureAwait(false);
                    await QueueObjectPacketToRegionAsync(objectId, MessageId.AgentRequestSit, SimMessages.RequestSit(_login!.Agent, _login.Session, objectId, offset), stop.Token).ConfigureAwait(false);
                    var response = await approval.ConfigureAwait(false);
                    await QueueMotionAsync(MotionCommand.Fly, MovementControls.None, TimeSpan.Zero, false, stop.Token).ConfigureAwait(false);
                    if (response.AutoPilot == true && seated.IsCompletedSuccessfully == false)
                    {
                        if (state.ParentLocalId != 0 || state.Position is not { } position || state.Rotation is not { } rotation)
                        {
                            throw new AvatarSeatingException("SitApproachRequiresObservedRootTransform");
                        }

                        var target = position + Vector3.Transform(response.Position, rotation);
                        if (float.IsFinite(target.X) == false || float.IsFinite(target.Y) == false || float.IsFinite(target.Z) == false)
                        {
                            throw new AvatarSeatingException("InvalidSitApproachTarget");
                        }

                        try
                        {
                            await _motion.QueueApproachAsync(target, response.Rotation, state.LocalId, stop.Token).ConfigureAwait(false);
                            // The actor may have observed server-side seating while the asynchronous event reader was still resuming.
                            if (Volatile.Read(ref _avatarParentId) != state.LocalId)
                            {
                                _events.TryWrite(new AvatarSitApproachReachedEvent(objectId, target));
                                await QueueObjectPacketAsync(MessageId.AgentSit, SimMessages.Sit(_login.Agent, _login.Session), stop.Token).ConfigureAwait(false);
                            }
                        }
                        finally
                        {
                            using var release = new CancellationTokenSource(TimeSpan.FromSeconds(2), _services.Time);
                            await _motion.ReleaseApproachAsync(stop.Token, release.Token).ConfigureAwait(false);
                        }
                    }

                    var avatar = await seated.ConfigureAwait(false);
                    _events.TryWrite(new AvatarSeatedEvent(objectId, avatar));
                    return avatar;
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
                {
                    throw new AvatarSeatingException("SitConfirmationTimeout");
                }
                finally
                {
                    stop.Cancel();
                    try
                    {
                        await Task.WhenAll(approval, seated).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested == true)
                    {
                    }
                }
            }
            catch (AvatarSeatingException error)
            {
                _events.TryWrite(new AvatarSeatingUnconfirmedEvent(objectId, error.Code));
                throw;
            }
            catch (OperationCanceledException) when (regionStop.IsCancellationRequested == true)
            {
                _events.TryWrite(new AvatarSeatingUnconfirmedEvent(objectId, "Canceled"));
                throw;
            }
            finally
            {
                _seatRequests.Release();
            }
        }

        private static async Task<AvatarSitResponseEvent> ReadSitApprovalAsync(EventSubscription<AvatarSitResponseEvent> events, Guid objectId, CancellationToken token)
        {
            await foreach (var update in events.ReadAllAsync(token).ConfigureAwait(false))
            {
                if (update.ObjectId == objectId)
                {
                    return update;
                }
            }

            throw new AvatarSeatingException("SitResponseStreamClosed");
        }

        private static async Task<SceneEntity> ReadSeatedAvatarAsync(EventSubscription<AvatarChangedEvent> events, Guid agentId, uint localId, CancellationToken token)
        {
            await foreach (var update in events.ReadAllAsync(token).ConfigureAwait(false))
            {
                if (update.Change != SceneChange.Removed && update.Entity.Id == agentId && update.Entity.ParentLocalId == localId)
                {
                    return update.Entity;
                }
            }

            throw new AvatarSeatingException("AvatarObservationStreamClosed");
        }
    }
}
