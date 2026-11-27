using System.Numerics;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>A cross-region teleport request was accepted by the simulator and is in progress.</summary>
    public sealed record RemoteTeleportAcceptedEvent(ulong DestinationHandle, Vector3 Position) : ClientEvent;

    public sealed record RemoteTeleportCancelledEvent(ulong DestinationHandle, string Code) : ClientEvent;

    public sealed class RemoteTeleportException : Exception
    {
        public RemoteTeleportException(string code, string detail) : base(code)
        {
            Code = code;
            Detail = detail;
        }

        public string Code { get; }
        public string Detail { get; }
    }

    internal sealed partial class ClientSession
    {
        /// <summary>The grid documents a limit of six teleports per minute; older grids may differ.</summary>
        private const int TeleportsPerMinute = 6;
        private static readonly TimeSpan s_teleportWindow = TimeSpan.FromMinutes(1);
        private readonly Queue<TimeSpan> _teleportRequests = new();

        private ulong _pendingTeleportHandle;
        private int _teleportPending;
        private TaskCompletionSource<RegionEnteredEvent>? _pendingTeleportCompletion;

        /// <summary>
        /// Requests a teleport to another region with the viewer's TeleportLocationRequest body and waits for the
        /// TeleportFinish promotion. Caller cancellation sends TeleportCancel; a deadline also cancels.
        /// </summary>
        public Task<RegionEnteredEvent> TeleportToRegionAsync(ulong regionHandle, Vector3 position, Vector3 lookAt, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(regionHandle, 0UL);
            if (regionHandle == _login?.RegionHandle)
            {
                throw new ArgumentOutOfRangeException(nameof(regionHandle), "Use the same-region teleport for this handle.");
            }

            if (IsFiniteTeleportVector(position) == false || IsFiniteTeleportVector(lookAt) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(position));
            }

            var login = RequireTeleportSession();
            return RunTeleportAsync(MessageId.TeleportLocationRequest,
                () => SimMessages.TeleportWithinRegion(login.Agent, login.Session, regionHandle, position, lookAt), false,
                regionHandle, position, token);
        }

        /// <summary>
        /// Teleports by landmark asset, which is what the viewer sends when a landmark is used. The destination handle is
        /// unknown until TeleportFinish, so the accepted event reports handle 0.
        /// </summary>
        public Task<RegionEnteredEvent> TeleportToLandmarkAsync(Guid landmarkId, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(landmarkId, Guid.Empty);
            var login = RequireTeleportSession();
            // TeleportLandmarkRequest is Zerocoded in the template.
            return RunTeleportAsync(MessageId.TeleportLandmarkRequest,
                () => SimMessages.TeleportByLandmark(login.Agent, login.Session, landmarkId), true, null, default, token);
        }

        /// <summary>
        /// Accepts a teleport lure. The template keeps TeleportFlags for compatibility, but the viewer documents it as
        /// derived simulator-side and sends 0 unless the agent is godlike.
        /// </summary>
        public Task<RegionEnteredEvent> TeleportToLureAsync(Guid lureId, uint teleportFlags, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(lureId, Guid.Empty);
            var login = RequireTeleportSession();
            return RunTeleportAsync(MessageId.TeleportLureRequest,
                () => SimMessages.TeleportByLure(login.Agent, login.Session, lureId, teleportFlags), false, null, default, token);
        }

        /// <summary>
        /// Teleports using the destination region UUID instead of its handle. The template defines TeleportRequest, but the
        /// viewer checkout has no send path for it, so this is offered as an unconfirmed alternative only.
        /// </summary>
        public Task<RegionEnteredEvent> TeleportToRegionIdAsync(Guid regionId, Vector3 position, Vector3 lookAt, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(regionId, Guid.Empty);
            if (IsFiniteTeleportVector(position) == false || IsFiniteTeleportVector(lookAt) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(position));
            }

            var login = RequireTeleportSession();
            return RunTeleportAsync(MessageId.TeleportRequest,
                () => SimMessages.TeleportByRegionId(login.Agent, login.Session, regionId, position, lookAt), false, null, position, token);
        }

        private LoginData RequireTeleportSession()
        {
            var login = _login ?? throw new InvalidOperationException("Teleport requires a ready session.");
            if (_ready == false || _closing == true)
            {
                throw new InvalidOperationException("Teleport requires a ready session.");
            }

            return login;
        }

        private async Task<RegionEnteredEvent> RunTeleportAsync(MessageId kind, Func<byte[]> buildBody, bool zeroCode,
            ulong? destinationHandle, Vector3 position, CancellationToken token)
        {
            if (Interlocked.CompareExchange(ref _teleportPending, 1, 0) != 0)
            {
                throw new InvalidOperationException("A teleport is already in progress.");
            }

            var entered = new TaskCompletionSource<RegionEnteredEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _pendingTeleportCompletion, entered);
            Interlocked.Exchange(ref _pendingTeleportHandle, destinationHandle ?? 0);
            using var subscription = _events.Subscribe<RegionEnteredEvent>(16);
            using var pumpStop = CancellationTokenSource.CreateLinkedTokenSource(_stopToken);
            var pump = PumpRegionEnteredAsync(subscription, entered, pumpStop.Token);
            try
            {
                ReserveTeleportSlot();
                await SendRawAsync(kind, buildBody(), true, zeroCode, token).ConfigureAwait(false);
                _events.TryWrite(new RemoteTeleportAcceptedEvent(destinationHandle ?? 0, position));
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45), _services.Time);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, deadline.Token);
                try
                {
                    return await entered.Task.WaitAsync(linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    await CancelTeleportAsync(Volatile.Read(ref _pendingTeleportHandle), "TeleportCancelledByCaller").ConfigureAwait(false);
                    throw;
                }
                catch (OperationCanceledException)
                {
                    await CancelTeleportAsync(Volatile.Read(ref _pendingTeleportHandle), "TeleportTimeout").ConfigureAwait(false);
                    throw new TimeoutException("The teleport did not finish in time.");
                }
            }
            finally
            {
                await pumpStop.CancelAsync().ConfigureAwait(false);
                await pump.ConfigureAwait(false);
                Volatile.Write(ref _pendingTeleportCompletion, null);
                Interlocked.Exchange(ref _pendingTeleportHandle, 0);
                Interlocked.Exchange(ref _teleportPending, 0);
            }
        }

        private void ReserveTeleportSlot()
        {
            var now = Now;
            while (_teleportRequests.Count > 0 && now - _teleportRequests.Peek() >= s_teleportWindow)
            {
                _teleportRequests.Dequeue();
            }

            if (_teleportRequests.Count >= TeleportsPerMinute)
            {
                throw new RemoteTeleportException("TeleportRateLimited", "The grid allows about six teleports per minute.");
            }

            _teleportRequests.Enqueue(now);
        }

        private async Task PumpRegionEnteredAsync(EventSubscription<RegionEnteredEvent> subscription, TaskCompletionSource<RegionEnteredEvent> entered, CancellationToken token)
        {
            try
            {
                await foreach (var update in subscription.ReadAllAsync(token).ConfigureAwait(false))
                {
                    entered.TrySetResult(update);
                    return;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
        }

        private Task SendRawAsync(MessageId kind, byte[] body, bool reliable, bool zeroCode, CancellationToken token)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_inbox.Writer.TryWrite(new SendRaw(kind, body, reliable, zeroCode, completion)) == false)
            {
                return Task.FromException(new InvalidOperationException("The session has closed."));
            }

            return completion.Task.WaitAsync(token);
        }

        private async Task CancelTeleportAsync(ulong regionHandle, string code)
        {
            if (_login is not { } login)
            {
                return;
            }

            try
            {
                await SendRawAsync(MessageId.TeleportCancel,
                    SimMessages.TeleportCancel(login.Agent, login.Session), true, false, _stopToken).ConfigureAwait(false);
                _events.TryWrite(new RemoteTeleportCancelledEvent(regionHandle, code));
            }
            catch (Exception error) when (error is ObjectException or InvalidOperationException)
            {
                // A closed circuit leaves the teleport outcome unknown; the caller already sees the cancellation.
            }
        }

        private void ObserveRemoteTeleport(Packet packet, LoginData login)
        {
            switch (packet.Message)
            {
                case MessageId.TeleportStart:
                    if (SimMessages.TryReadTeleportStart(packet.Body, out var flags) == true)
                    {
                        _events.TryWrite(new RemoteTeleportStartedEvent(flags));
                    }

                    break;
                case MessageId.TeleportFailed:
                    var handle = Volatile.Read(ref _pendingTeleportHandle);
                    if (Volatile.Read(ref _teleportPending) != 0
                        && SimMessages.TryReadTeleportFailure(packet.Body, out var failure) == true
                        && failure.AgentId == login.Agent)
                    {
                        _events.TryWrite(new RemoteTeleportCancelledEvent(handle, "TeleportFailed"));
                        Volatile.Read(ref _pendingTeleportCompletion)?.TrySetException(
                            new RemoteTeleportException("RemoteTeleportFailed", failure.Reason));
                    }

                    break;
            }
        }
    }
}