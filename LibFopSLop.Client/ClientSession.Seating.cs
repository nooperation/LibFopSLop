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
                // A seated avatar can be parented to the picked part or, on some servers, to its linkset root.
                var seatParents = new HashSet<uint> { state.LocalId };
                var seatObjects = new HashSet<Guid> { objectId };
                if (state.ParentLocalId != 0 && Objects.TryGetRoot(objectId, out var seatRoot) == true)
                {
                    seatParents.Add(seatRoot.LocalId);
                    seatObjects.Add(seatRoot.Id);
                }
                using var approvals = subscribeApprovals();
                using var avatars = subscribeAvatars();
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20), _services.Time);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
                var approval = ReadSitApprovalAsync(approvals, seatObjects, stop.Token);
                var seated = ReadSeatedAvatarAsync(avatars, _login!.Agent, seatParents, stop.Token);
                try
                {
                    await QueueMotionAsync(MotionCommand.Stop, MovementControls.None, TimeSpan.Zero, false, stop.Token).ConfigureAwait(false);
                    await QueueObjectPacketToRegionAsync(objectId, MessageId.AgentRequestSit, SimMessages.RequestSit(_login!.Agent, _login.Session, objectId, offset), stop.Token).ConfigureAwait(false);
                    var response = await approval.ConfigureAwait(false);
                    await QueueMotionAsync(MotionCommand.Fly, MovementControls.None, TimeSpan.Zero, false, stop.Token).ConfigureAwait(false);
                    if (response.AutoPilot == true && seated.IsCompletedSuccessfully == false
                        && seatParents.Contains(Volatile.Read(ref _avatarParentId)) == false)
                    {
                        // The viewer skips autopilot when already sitting on this linkset (llviewermessage.cpp:4249).
                        if (Volatile.Read(ref _avatarParentId) != 0)
                        {
                            throw new AvatarSeatingException("SitApproachAvatarParented:" + Volatile.Read(ref _avatarParentId)
                                + ":seat=" + string.Join(',', seatParents));
                        }

                        // The simulator may name either the picked part or its root in SitObject.
                        if (Objects.TryGetWorldTransform(response.ObjectId, out var seatPosition, out var seatRotation) == false
                            && Objects.TryGetWorldTransform(objectId, out seatPosition, out seatRotation) == false)
                        {
                            throw new AvatarSeatingException("SitApproachRequiresObservedSeatTransform");
                        }

                        var target = seatPosition + Vector3.Transform(response.Position, seatRotation);
                        if (float.IsFinite(target.X) == false || float.IsFinite(target.Y) == false || float.IsFinite(target.Z) == false)
                        {
                            throw new AvatarSeatingException("InvalidSitApproachTarget");
                        }

                        try
                        {
                            await _motion.QueueApproachAsync(target, response.Rotation, seatParents, stop.Token).ConfigureAwait(false);
                            // The actor may have observed server-side seating while the asynchronous event reader was still resuming.
                            if (seatParents.Contains(Volatile.Read(ref _avatarParentId)) == false)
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

        private static async Task<AvatarSitResponseEvent> ReadSitApprovalAsync(EventSubscription<AvatarSitResponseEvent> events,
            IReadOnlySet<Guid> seatObjects, CancellationToken token)
        {
            await foreach (var update in events.ReadAllAsync(token).ConfigureAwait(false))
            {
                if (seatObjects.Contains(update.ObjectId))
                {
                    return update;
                }
            }

            throw new AvatarSeatingException("SitResponseStreamClosed");
        }

        private static async Task<SceneEntity> ReadSeatedAvatarAsync(EventSubscription<AvatarChangedEvent> events, Guid agentId,
            IReadOnlySet<uint> seatLocalIds, CancellationToken token)
        {
            await foreach (var update in events.ReadAllAsync(token).ConfigureAwait(false))
            {
                if (update.Change != SceneChange.Removed && update.Entity.Id == agentId && seatLocalIds.Contains(update.Entity.ParentLocalId))
                {
                    return update.Entity;
                }
            }

            throw new AvatarSeatingException("AvatarObservationStreamClosed");
        }
    }
}
