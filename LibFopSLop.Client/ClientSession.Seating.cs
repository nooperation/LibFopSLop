using System.Numerics;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record AvatarSitResponseEvent(Guid ObjectId, bool AutoPilot, Vector3 Position, Quaternion Rotation, Vector3 CameraEye, Vector3 CameraAt, bool ForceMouselook) : ClientEvent;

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
        private int _sitRequestInFlight;
        private static readonly TimeSpan s_seatChangeTime = TimeSpan.FromSeconds(3);

        public async Task<SceneEntity> SitOnObjectAsync(
            Guid objectId,
            Vector3 offset,
            Func<EventSubscription<AvatarSitResponseEvent>> subscribeApprovals,
            Func<EventSubscription<AvatarChangedEvent>> subscribeAvatars,
            CancellationToken token)
        {
            await EnterSeatRegionAsync(objectId, token).ConfigureAwait(false);
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _seatRequests.WaitAsync(regionStop.Token).ConfigureAwait(false);
            Volatile.Write(ref _sitRequestInFlight, 1);
            try
            {
                var state = await Objects.GetStateAsync(objectId, regionStop.Token).ConfigureAwait(false);
                // A seated avatar can be parented to the picked part or, on some servers, to its linkset root.
                var seatParents = new HashSet<uint> { state.LocalId };
                var seatObjects = new HashSet<Guid> { objectId };
                var seatRoot = Objects.TryGetRoot(objectId, out var foundRoot) == true ? foundRoot : state;
                if (state.ParentLocalId != 0 && Objects.TryGetRoot(objectId, out var seatRootLink) == true)
                {
                    seatParents.Add(seatRootLink.LocalId);
                    seatObjects.Add(seatRootLink.Id);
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
                    if (response.AutoPilot == true && Volatile.Read(ref _avatarParentId) != 0
                        && await ReachesSeatAsync(seatRoot, s_seatChangeTime, stop.Token).ConfigureAwait(false) == false)
                    {
                        // From one seat to another the simulator moves the avatar itself, whatever it says about autopilot.
                        // When it does not, the avatar gets up and asks again from where it then stands.
                        await QueueMotionAsync(MotionCommand.Stand, MovementControls.None, null, false, stop.Token).ConfigureAwait(false);
                        await ReachesSeatAsync(null, s_seatChangeTime, stop.Token).ConfigureAwait(false);
                        approval = ReadSitApprovalAsync(approvals, seatObjects, stop.Token);
                        await QueueObjectPacketToRegionAsync(objectId, MessageId.AgentRequestSit, SimMessages.RequestSit(_login!.Agent, _login.Session, objectId, offset), stop.Token).ConfigureAwait(false);
                        response = await approval.ConfigureAwait(false);
                    }

                    await QueueMotionAsync(MotionCommand.Fly, MovementControls.None, TimeSpan.Zero, false, stop.Token).ConfigureAwait(false);
                    if (response.AutoPilot == true && seated.IsCompletedSuccessfully == false
                        && IsSeatedOnRoot(seatRoot) == false)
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

                        // The seat's position is in its own region's frame; a seat across a border is re-based per tick.
                        var seatRegion = Objects.TryGetRegionHandle(objectId, out var seatRegionHandle) ? seatRegionHandle : 0UL;
                        try
                        {
                            await _motion.QueueApproachAsync(target, response.Rotation, seatParents, stop.Token, seatRegion).ConfigureAwait(false);
                            // The actor may have observed server-side seating while the asynchronous event reader was still resuming.
                            if (IsSeatedOnRoot(seatRoot) == false)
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
                Volatile.Write(ref _sitRequestInFlight, 0);
                _seatRequests.Release();
            }
        }

        /// <summary>
        /// A simulator refuses a sit from a child agent ("Can't sit on object because it is not in the same region as
        /// you"), so for a seat across a border this walks toward the seat until the agent's region is the seat's and
        /// that region is ready, then returns. The official viewer stops at the alert; walking first is our
        /// divergence so a visible neighbour seat still works. Without an observed seat it returns at once and the
        /// simulator's answer stands.
        /// </summary>
        private async Task EnterSeatRegionAsync(Guid objectId, CancellationToken token)
        {
            if (Objects.TryGetRegionHandle(objectId, out var seatRegion) == false
                || _login is not { } login
                || seatRegion == 0
                || seatRegion == login.RegionHandle
                || Objects.TryGetWorldTransform(objectId, out var seatPosition, out _) == false)
            {
                return;
            }

            var global = new Vector3(
                (float)((double)((seatRegion >> 32) & 0xFFFF_FFFF) + seatPosition.X),
                (float)((double)(seatRegion & 0xFFFF_FFFF) + seatPosition.Y),
                seatPosition.Z);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30), _services.Time);
            using var walkStop = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
            var walk = _motion.QueueWalkToAsync(global, walkStop.Token);
            try
            {
                while (walk.IsCompleted == false && _login?.RegionHandle != seatRegion)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(100), _services.Time, walkStop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && token.IsCancellationRequested == false)
            {
                throw new AvatarSeatingException("SitRegionCrossingTimeout");
            }
            finally
            {
                // Crossed (or arrived): stop walking; the sit request walks the rest when the simulator asks.
                walkStop.Cancel();
                try
                {
                    await walk.ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is OperationCanceledException or AvatarSeatingException)
                {
                }
            }

            // The new region's capabilities and movement arrive a moment after the crossing.
            while (_regionContext is not { } context
                || context.Token.IsCancellationRequested
                || context.Movement.RegionHandle != _login?.RegionHandle)
            {
                if (deadline.IsCancellationRequested)
                {
                    throw new AvatarSeatingException("SitRegionNotReady");
                }

                await Task.Delay(TimeSpan.FromMilliseconds(100), _services.Time, token).ConfigureAwait(false);
            }

            // A crossing resets the object table; the seat comes back with the new circuit's first updates.
            while (Objects.TryGetRegionHandle(objectId, out _) == false)
            {
                if (deadline.IsCancellationRequested)
                {
                    throw new AvatarSeatingException("SitSeatNotObservedAfterCrossing");
                }

                await Task.Delay(TimeSpan.FromMilliseconds(100), _services.Time, token).ConfigureAwait(false);
            }
        }

        /// <summary>Applies every AvatarSitResponse, including unsolicited ones, as process_avatar_sit_response does.</summary>
        private void ObserveAvatarSitResponse(SimSitResponse sit, LoginData login)
        {
            if (_movement is { } movement)
            {
                _motion.ClearFlying(login, movement);
            }

            _events.TryWrite(new AvatarSitResponseEvent(sit.ObjectId, sit.AutoPilot, sit.Position, sit.Rotation, sit.CameraEye, sit.CameraAt, sit.ForceMouselook));

            // A solicited response is driven by SitOnObjectAsync, which owns the approach and AgentSit handshake.
            if (sit.AutoPilot == false || Volatile.Read(ref _sitRequestInFlight) != 0)
            {
                return;
            }

            if (Objects.TryGetRoot(sit.ObjectId, out var seatRoot) == false || IsSeatedOnRoot(seatRoot) == true)
            {
                return;
            }

            _ = RunUnsolicitedSitApproachAsync(sit, seatRoot);
        }

        /// <summary>Waits until the avatar sits on this linkset, or with null until it sits on nothing. False when it does not in that time.</summary>
        private async Task<bool> ReachesSeatAsync(WorldObjectSnapshot? seatRoot, TimeSpan time, CancellationToken token)
        {
            var end = _services.Time.GetUtcNow() + time;
            while ((seatRoot is null ? Volatile.Read(ref _avatarParentId) == 0 : IsSeatedOnRoot(seatRoot)) == false)
            {
                if (_services.Time.GetUtcNow() >= end)
                {
                    return false;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(100), _services.Time, token).ConfigureAwait(false);
            }

            return true;
        }

        /// <summary>Compares linkset roots, matching gAgentAvatarp->getRoot() == object->getRoot().</summary>
        private bool IsSeatedOnRoot(WorldObjectSnapshot seatRoot)
        {
            var parent = Volatile.Read(ref _avatarParentId);
            if (parent == 0)
            {
                return false;
            }

            if (parent == seatRoot.LocalId)
            {
                return true;
            }

            var region = _login?.RegionHandle ?? 0;
            return Objects.TryGetRootByLocalId(region, parent, out var parentRoot) && parentRoot.Id == seatRoot.Id;
        }

        /// <summary>
        /// Runs the viewer's autopilot arrival for a server-initiated sit approval: approach the computed sit spot and
        /// send AgentSit when the approach finishes. Failure is published as AvatarSeatingUnconfirmedEvent because no
        /// caller is waiting on this response.
        /// </summary>
        private async Task RunUnsolicitedSitApproachAsync(SimSitResponse sit, WorldObjectSnapshot seatRoot)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(_stopToken, context.Token);
            try
            {
                if (Volatile.Read(ref _avatarParentId) != 0)
                {
                    if (await ReachesSeatAsync(seatRoot, s_seatChangeTime, stop.Token).ConfigureAwait(false))
                    {
                        return;
                    }

                    throw new AvatarSeatingException("SitApproachAvatarParented:" + Volatile.Read(ref _avatarParentId));
                }

                if (Objects.TryGetWorldTransform(sit.ObjectId, out var seatPosition, out var seatRotation) == false)
                {
                    throw new AvatarSeatingException("SitApproachRequiresObservedSeatTransform");
                }

                var target = seatPosition + Vector3.Transform(sit.Position, seatRotation);
                if (float.IsFinite(target.X) == false || float.IsFinite(target.Y) == false || float.IsFinite(target.Z) == false)
                {
                    throw new AvatarSeatingException("InvalidSitApproachTarget");
                }

                var seatParents = new HashSet<uint> { seatRoot.LocalId };
                if (Objects.TryGetObserved(sit.ObjectId, out var seat))
                {
                    seatParents.Add(seat.LocalId);
                }

                var seatRegion = Objects.TryGetRegionHandle(sit.ObjectId, out var seatRegionHandle) ? seatRegionHandle : 0UL;
                await _motion.QueueApproachAsync(target, sit.Rotation, seatParents, stop.Token, seatRegion).ConfigureAwait(false);
                if (IsSeatedOnRoot(seatRoot) == false)
                {
                    _events.TryWrite(new AvatarSitApproachReachedEvent(sit.ObjectId, target));
                    await QueueObjectPacketAsync(MessageId.AgentSit, SimMessages.Sit(_login!.Agent, _login.Session), stop.Token)
                        .ConfigureAwait(false);
                }
            }
            catch (AvatarSeatingException error)
            {
                _events.TryWrite(new AvatarSeatingUnconfirmedEvent(sit.ObjectId, error.Code));
            }
            catch (OperationCanceledException)
            {
                _events.TryWrite(new AvatarSeatingUnconfirmedEvent(sit.ObjectId, "SitApproachCanceled"));
            }
            catch (Exception)
            {
                _events.TryWrite(new AvatarSeatingUnconfirmedEvent(sit.ObjectId, "SitApproachFailed"));
            }
            finally
            {
                using var release = new CancellationTokenSource(TimeSpan.FromSeconds(2), _services.Time);
                try
                {
                    await _motion.ReleaseApproachAsync(stop.Token, release.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }
        }

        private static async Task<AvatarSitResponseEvent> ReadSitApprovalAsync(EventSubscription<AvatarSitResponseEvent> events, IReadOnlySet<Guid> seatObjects, CancellationToken token)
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

        private static async Task<SceneEntity> ReadSeatedAvatarAsync(EventSubscription<AvatarChangedEvent> events, Guid agentId, IReadOnlySet<uint> seatLocalIds, CancellationToken token)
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
