using System.Numerics;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record LocalTeleportResult(ulong RegionHandle, Vector3 Position, Vector3 LookAt, uint LocationId, uint Flags, uint PacketSequence)
    {
        /// <summary>Where the agent was before, when that was known.</summary>
        public Vector3? Origin { get; init; }
    }

    public sealed record LocalTeleportCompletedEvent(LocalTeleportResult Teleport) : ClientEvent;
    public sealed record LocalTeleportUnconfirmedEvent(string Code) : ClientEvent;

    public sealed class LocalTeleportException : Exception
    {
        public LocalTeleportException(string code) : base(code)
        {
            Code = code;
        }
        public string Code { get; }
    }

    internal sealed partial class ClientSession
    {
        private readonly SemaphoreSlim _localTeleports = new(1, 1);
        private LocalTeleportRequest? _pendingLocalTeleport;
        private uint? _lastTeleportSequence;

        internal async Task<LocalTeleportResult> TeleportWithinRegionAsync(Vector3 position, Vector3 lookAt, CancellationToken token)
        {
            var context = GetRegionContext();
            using var regionStop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            await _localTeleports.WaitAsync(regionStop.Token).ConfigureAwait(false);
            var id = Guid.NewGuid();
            try
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30), _services.Time);
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(regionStop.Token, deadline.Token);
                var completion = new TaskCompletionSource<LocalTeleportResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                stop.Token.ThrowIfCancellationRequested();
                if (Interlocked.Increment(ref _queuedObjectCommands) > ObjectCommandLimit)
                {
                    Interlocked.Decrement(ref _queuedObjectCommands);
                    throw new LocalTeleportException("LocalTeleportCommandQueueFull");
                }
                var request = new LocalTeleportRequest(id, position, lookAt, stop.Token, completion);
                if (WriteInbox(request) == false)
                {
                    Interlocked.Decrement(ref _queuedObjectCommands);
                    throw new LocalTeleportException("LocalTeleportSessionClosed");
                }
                try
                {
                    return await completion.Task.WaitAsync(stop.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (deadline.IsCancellationRequested == true && regionStop.IsCancellationRequested == false)
                {
                    throw new LocalTeleportException("LocalTeleportConfirmationTimeout");
                }
            }
            catch (LocalTeleportException error)
            {
                _events.TryWrite(new LocalTeleportUnconfirmedEvent(error.Code));
                throw;
            }
            finally
            {
                if (Volatile.Read(ref _pendingLocalTeleport)?.Id == id)
                {
                    // Given up. The session loop opens the gate as well, but the caller may teleport again before it runs.
                    _teleportMoving = false;
                }

                WriteInbox(new CancelLocalTeleport(id));
                _localTeleports.Release();
            }
        }

        private void HandleLocalTeleportRequest(LocalTeleportRequest request)
        {
            Interlocked.Decrement(ref _queuedObjectCommands);
            if (request.Token.IsCancellationRequested == true)
            {
                request.Completion.TrySetCanceled(request.Token);
                return;
            }
            if (_ready == false || _closing == true || _login is not { } login || _movement is not { } movement
                || _pendingLocalTeleport is not null || _avatarParentId != 0 || _objectPackets.Count >= ObjectCommandLimit)
            {
                request.Completion.TrySetException(new LocalTeleportException("LocalTeleportUnavailableStandFirst"));
                return;
            }
            _motion.PrepareLocalTeleport(login, movement);
            _pendingLocalTeleport = request;
            var body = SimMessages.TeleportWithinRegion(login.Agent, login.Session, login.RegionHandle, request.Position, request.LookAt);
            var sequence = _circuit.Send(MessageId.TeleportLocationRequest, body, true, false, Now);
            _objectPackets.Add(sequence);
        }

        private void CancelPendingLocalTeleport(Guid id)
        {
            if (_pendingLocalTeleport?.Id == id)
            {
                // Nothing answered: the simulator may have announced a start, and that must not hold the agent for good.
                _pendingLocalTeleport = null;
                _teleportMoving = false;
            }
        }

        private void ObserveLocalTeleport(Packet packet)
        {
            if (_lastTeleportSequence is { } previous && unchecked((int)(packet.Sequence - previous)) <= 0)
            {
                return;
            }
            if (SimMessages.TryReadLocalTeleport(packet.Body, out var teleport) == false
                || teleport.AgentId != AgentId || IsFiniteTeleportVector(teleport.Position) == false || IsFiniteTeleportVector(teleport.LookAt) == false)
            {
                _events.TryWrite(new LocalTeleportUnconfirmedEvent("MalformedOrForeignLocalTeleport"));
                return;
            }
            _lastTeleportSequence = packet.Sequence;
            var origin = _avatarPosition;
            // A simulator may announce TeleportStart before completing the move locally. TeleportLocal is
            // the terminal message for this teleport, so movement must resume before the new AgentUpdate.
            _teleportMoving = false;
            var login = _login!;
            if (_avatarSequence is not { } avatarSequence || unchecked((int)(packet.Sequence - avatarSequence)) > 0)
            {
                _avatarSequence = packet.Sequence;
                _avatarParentId = 0;
                UpdateAvatarPosition(login.RegionHandle, teleport.Position);
            }
            if (_movement is { } movement)
            {
                _movement = movement with { Position = teleport.Position, LookAt = teleport.LookAt };
                _motion.ApplyLocalTeleport(login, _movement.Value, teleport.LookAt, teleport.Flags);
            }
            var result = new LocalTeleportResult(login.RegionHandle, teleport.Position, teleport.LookAt, teleport.LocationId, teleport.Flags, packet.Sequence) { Origin = origin };
            _events.TryWrite(new LocalTeleportCompletedEvent(result));
            if (Volatile.Read(ref _teleportPending) != 0 && Volatile.Read(ref _pendingTeleportCompletion) is { } remote)
            {
                // A landmark or lure in the current region completes through TeleportLocal rather than RegionEntered.
                _teleportMoving = false;
                remote.TrySetResult(new RegionEnteredEvent(_regionName, login.RegionHandle) { Flags = _regionFlags });
            }
            var pending = _pendingLocalTeleport;
            _pendingLocalTeleport = null;
            if (pending?.Token.IsCancellationRequested == false)
            {
                pending.Completion.TrySetResult(result);
            }
        }

        private void ObserveLocalTeleportFailure(Packet packet)
        {
            if (_lastTeleportSequence is { } previous && unchecked((int)(packet.Sequence - previous)) <= 0)
            {
                return;
            }
            if (SimMessages.TryReadTeleportFailure(packet.Body, out var failure) == false || failure.AgentId != AgentId)
            {
                _events.TryWrite(new LocalTeleportUnconfirmedEvent("MalformedOrForeignTeleportFailure"));
                return;
            }
            _lastTeleportSequence = packet.Sequence;
            var pending = _pendingLocalTeleport;
            _pendingLocalTeleport = null;
            if (pending is not null)
            {
                pending.Completion.TrySetException(new LocalTeleportException("LocalTeleportRejected"));
            }
            else
            {
                _events.TryWrite(new LocalTeleportUnconfirmedEvent("UnsolicitedTeleportFailure"));
            }
        }

        internal static bool IsFiniteTeleportVector(Vector3 value)
        {
            return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
        }

        private sealed record LocalTeleportRequest(Guid Id, Vector3 Position, Vector3 LookAt, CancellationToken Token, TaskCompletionSource<LocalTeleportResult> Completion) : Input;
        private sealed record CancelLocalTeleport(Guid Id) : Input;
    }
}
