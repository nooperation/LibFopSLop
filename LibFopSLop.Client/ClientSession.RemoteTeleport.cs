using System.Numerics;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    /// <summary>A cross-region teleport request was accepted by the simulator and is in progress.</summary>
    public sealed record RemoteTeleportAcceptedEvent(ulong DestinationHandle, Vector3 Position) : ClientEvent;

    public sealed record RemoteTeleportCancelledEvent(ulong DestinationHandle, string Code) : ClientEvent;
    /// <summary>
    /// A teleport of ours was refused because the region has no room. <see cref="TeleportClient.TryAgainAsync"/> repeats it.
    /// The handle is 0 and the name null when they are not known, as for a landmark.
    /// </summary>
    public sealed record TeleportRegionFullEvent(ulong DestinationHandle, string? RegionName) : ClientEvent;

    /// <summary>
    /// A teleport was refused because the resident does not want to see content of the region's rating, or may not.
    /// <paramref name="IsOurs"/> is false for one the simulator started by itself. The handle is 0 and the name null when
    /// they are not known.
    /// </summary>
    public sealed record TeleportRatingRefusedEvent(ulong DestinationHandle, string? RegionName, MaturityPreference Rating, bool IsOurs) : ClientEvent;

    public sealed class RemoteTeleportException : Exception
    {
        /// <summary>The <see cref="Code"/> of a teleport the user called off with <see cref="TeleportClient.CancelAsync"/>.</summary>
        public const string Cancelled = "TeleportCancelled";

        /// <summary>The <see cref="Code"/> of a teleport not sent, because it would be one too many for the grid's limit.</summary>
        public const string RateLimited = "TeleportRateLimited";

        public RemoteTeleportException(string code, string detail) : base(code)
        {
            Code = code;
            Detail = detail;
        }

        public string Code { get; }
        public string Detail { get; }

        /// <summary>The AlertInfo message id supplied by the simulator, when one was present.</summary>
        public string? AlertId { get; init; }

        /// <summary>The REGION_NAME substituted into the reason, when the alert supplied it.</summary>
        public string? RegionName { get; init; }

        /// <summary>The AlertInfo parameters as the simulator sent them (LLSD, as XML or notation), empty when there were none.</summary>
        public string AlertParameters { get; init; } = string.Empty;

        /// <summary>The region's content rating, when that was the reason (RegionTPAccessBlocked, or TeleportEntryAccessBlocked, with _region_access).</summary>
        public MaturityPreference? RefusedRating { get; init; }

        /// <summary>A _region_access value: SIM_ACCESS_PG 13, SIM_ACCESS_MATURE 21, SIM_ACCESS_ADULT 42.</summary>
        public static MaturityPreference? ReadRating(string? access) => int.TryParse(access, out var value)
            ? value switch
            {
                >= 42 => MaturityPreference.Adult,
                >= 21 => MaturityPreference.Mature,
                >= 13 => MaturityPreference.Pg,
                _ => null,
            }
            : null;

        /// <summary>
        /// Whether the region was full (notifications.xml FullRegionTryAgain, FullRegionCantEnter, NoEnterRegionMaybeFull), so
        /// that the same teleport may work later. Older simulators send only the text.
        /// </summary>
        public bool IsRegionFull => AlertId is "FullRegionTryAgain" or "FullRegionCantEnter" or "NoEnterRegionMaybeFull"
            || Detail.Contains("region is full", StringComparison.OrdinalIgnoreCase)
            || Detail.Contains("currently full", StringComparison.OrdinalIgnoreCase);
    }

    internal sealed partial class ClientSession
    {
        /// <summary>The grid documents a limit of six teleports per minute; older grids may differ.</summary>
        private const int TeleportsPerMinute = 6;
        private static readonly TimeSpan s_teleportWindow = TimeSpan.FromMinutes(1);
        private readonly Queue<TimeSpan> _teleportRequests = new();

        private ulong _pendingTeleportHandle;
        private int _teleportPending;
        private volatile bool _teleportMoving;

        /// <summary>
        /// How long a teleport the simulator announced may stay unfinished when no request of ours is waiting for it.
        /// The viewer gives up after 15 s plus 3 s for each worn object (llviewerdisplay.cpp:122-124,280-287); this is
        /// the limit <see cref="RunTeleportAsync"/> uses.
        /// </summary>
        private static readonly TimeSpan s_teleportExpiry = TimeSpan.FromSeconds(45);
        private TimeSpan _teleportMovingSince;
        private TaskCompletionSource<RegionEnteredEvent>? _pendingTeleportCompletion;

        /// <summary>
        /// Requests a teleport to a region with the viewer's TeleportLocationRequest body and waits for the TeleportFinish
        /// promotion, or for TeleportLocal when it is the region the agent is in. Caller cancellation sends
        /// TeleportCancel; a deadline also cancels.
        /// </summary>
        public Task<RegionEnteredEvent> TeleportToRegionAsync(ulong regionHandle, Vector3 position, Vector3 lookAt, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(regionHandle, 0UL);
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
            var login = RequireTeleportSession();
            // A null landmark id is the viewer's teleport-home form.
            // TeleportLandmarkRequest is Zerocoded in the template.
            return RunTeleportAsync(MessageId.TeleportLandmarkRequest, () => SimMessages.TeleportByLandmark(login.Agent, login.Session, landmarkId), true, null, default, token);
        }

        /// <summary>
        /// Accepts a teleport lure. The template's TeleportFlags field is legacy and simulator-derived, so the public
        /// API defaults ordinary lure acceptance to <c>TeleportFlags.ViaLure</c> (llagent.cpp:4396-4404).
        /// </summary>
        public Task<RegionEnteredEvent> TeleportToLureAsync(Guid lureId, uint teleportFlags, CancellationToken token)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(lureId, Guid.Empty);
            var login = RequireTeleportSession();
            return RunTeleportAsync(MessageId.TeleportLureRequest, () => SimMessages.TeleportByLure(login.Agent, login.Session, lureId, teleportFlags), false, null, default, token);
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

        private async Task<RegionEnteredEvent> RunTeleportAsync(MessageId kind, Func<byte[]> buildBody, bool zeroCode, ulong? destinationHandle, Vector3 position, CancellationToken token)
        {
            if (Interlocked.CompareExchange(ref _teleportPending, 1, 0) != 0)
            {
                throw new InvalidOperationException("A teleport is already in progress.");
            }

            if (_teleportMoving == true)
            {
                Interlocked.Exchange(ref _teleportPending, 0);
                throw new InvalidOperationException("A teleport is already in progress.");
            }

            if (_avatarParentId != 0)
            {
                // teleportCore stands a seated avatar up before sending any teleport request.
                await QueueMotionAsync(MotionCommand.Stand, MovementControls.None, null, false, token).ConfigureAwait(false);
            }

            var entered = new TaskCompletionSource<RegionEnteredEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _pendingTeleportCompletion, entered);
            Interlocked.Exchange(ref _pendingTeleportHandle, destinationHandle ?? 0);
            using var subscription = _events.Subscribe<RegionEnteredEvent>(16);
            using var pumpStop = CancellationTokenSource.CreateLinkedTokenSource(_stopToken);
            var pump = PumpRegionEnteredAsync(subscription, entered, destinationHandle, pumpStop.Token);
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
                    _teleportMoving = false;
                    throw;
                }
                catch (OperationCanceledException)
                {
                    await CancelTeleportAsync(Volatile.Read(ref _pendingTeleportHandle), "TeleportTimeout").ConfigureAwait(false);
                    _teleportMoving = false;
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
                throw new RemoteTeleportException(RemoteTeleportException.RateLimited, "The grid allows about six teleports per minute.");
            }

            _teleportRequests.Enqueue(now);
        }

        private async Task PumpRegionEnteredAsync(
            EventSubscription<RegionEnteredEvent> subscription,
            TaskCompletionSource<RegionEnteredEvent> entered,
            ulong? destinationHandle,
            CancellationToken token)
        {
            try
            {
                await foreach (var update in subscription.ReadAllAsync(token).ConfigureAwait(false))
                {
                    // A late region-entry event from the previous region must not complete a new
                    // teleport request; the caller waits for the requested destination.
                    if (destinationHandle is { } expected && update.RegionHandle != expected)
                    {
                        continue;
                    }

                    // A simulator may complete a cross-region teleport as a CrossedRegion handoff,
                    // which (unlike TeleportFinish/TeleportLocal) does not clear the TeleportStart
                    // movement gate. The destination region has entered, so movement must resume or
                    // every later AgentUpdate stays suppressed.
                    _teleportMoving = false;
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
            if (WriteInbox(new SendRaw(kind, body, reliable, zeroCode, completion)) == false)
            {
                return Task.FromException(new InvalidOperationException("The session has closed."));
            }

            return completion.Task.WaitAsync(token);
        }

        /// <summary>
        /// Cancels any teleport in progress, including a simulator-initiated TeleportStart that no local request owns,
        /// by sending the viewer TeleportCancel. A late TeleportFinish still promotes the new region as the viewer does.
        /// </summary>
        public async Task CancelPendingTeleportAsync(CancellationToken token)
        {
            if (_login is not { } login)
            {
                throw new InvalidOperationException("Teleport cancellation requires a ready session.");
            }
            if (Volatile.Read(ref _pendingTeleportCompletion) is null
                && Interlocked.CompareExchange(ref _teleportPending, 0, 0) == 0
                && _teleportMoving == false)
            {
                throw new InvalidOperationException("No teleport is in progress.");
            }

            await SendTeleportCancelAsync(Volatile.Read(ref _pendingTeleportHandle), "TeleportCancelledByCaller", token).ConfigureAwait(false);
            _teleportMoving = false;

            // Whoever waits for this teleport learns now that it is off, not at the 45 s deadline
            Volatile.Read(ref _pendingTeleportCompletion)?.TrySetException(
                new RemoteTeleportException(RemoteTeleportException.Cancelled, "The teleport was cancelled."));
        }

        private async Task CancelTeleportAsync(ulong regionHandle, string code)
        {
            await SendTeleportCancelAsync(regionHandle, code, _stopToken).ConfigureAwait(false);
        }

        private async Task SendTeleportCancelAsync(ulong regionHandle, string code, CancellationToken token)
        {
            if (_login is not { } login)
            {
                return;
            }

            try
            {
                await SendRawAsync(MessageId.TeleportCancel, SimMessages.TeleportCancel(login.Agent, login.Session), true, false, token).ConfigureAwait(false);
                _events.TryWrite(new RemoteTeleportCancelledEvent(regionHandle, code));
            }
            catch (Exception error) when (error is ObjectException or InvalidOperationException or OperationCanceledException)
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
                        var wasMoving = _teleportMoving;
                        _teleportMoving = true;
                        _teleportMovingSince = Now;
                        _events.TryWrite(new RemoteTeleportStartedEvent(flags));
                        if (wasMoving == false)
                        {
                            // The departure half of the teleport spiral (llviewermessage.cpp:2847): the
                            // official sends it at TeleportFinish on the old circuit; sending it here,
                            // while that circuit is still the active one, avoids the promotion race.
                            QueueTeleportDepartureEffect(login.RegionHandle);
                        }
                    }

                    break;
                case MessageId.TeleportFailed:
                    _teleportMoving = false;
                    if (SimMessages.TryReadTeleportFailure(packet.Body, out var failure) == true)
                    {
                        ObserveTeleportFailureLlsd(failure, login);
                    }

                    break;
            }
        }

        /// <summary>Applies TeleportFailed from either the UDP form or its EventQueueGet LLSD form.</summary>
        internal void ObserveTeleportFailureLlsd(SimTeleportFailure failure, LoginData login)
        {
            if (failure.AgentId != login.Agent)
            {
                return;
            }

            // EventQueueGet can deliver the failure without a UDP TeleportFailed, so clear the movement gate here as
            // well, whoever started the teleport: a move within the region and a script's teleport have no remote
            // request waiting, and a gate left closed stops all movement and every later teleport.
            var announced = _teleportMoving;
            _teleportMoving = false;

            // Read before the local teleport's caller hears of it: it may ask for another at once, which this is not about
            var isPending = Volatile.Read(ref _teleportPending) != 0;
            var handle = Volatile.Read(ref _pendingTeleportHandle);
            var completion = Volatile.Read(ref _pendingTeleportCompletion);
            if (_pendingLocalTeleport is { } local)
            {
                _pendingLocalTeleport = null;
                local.Completion.TrySetException(new LocalTeleportException("LocalTeleportRejected"));
            }

            var alert = failure.Alerts.FirstOrDefault(item => item.Message.Length > 0);
            var alertParameters = LlsdSerialized.ReadStringMap(System.Text.Encoding.UTF8.GetBytes(alert?.ExtraParameters ?? string.Empty));
            var regionName = TeleportAlertValue(alertParameters, "REGION_NAME");
            var rating = alert?.Message is "RegionTPAccessBlocked" or "TeleportEntryAccessBlocked" ? RemoteTeleportException.ReadRating(TeleportAlertValue(alertParameters, "_region_access")) : null;
            if (rating is { } refused)
            {
                _events.TryWrite(new TeleportRatingRefusedEvent(isPending ? handle : 0, regionName, refused, isPending));
            }

            if (isPending == false)
            {
                if (announced)
                {
                    // One the simulator started by itself: nobody waits for it, but it was announced
                    _events.TryWrite(new RemoteTeleportCancelledEvent(0, "TeleportFailed"));
                }

                return;
            }

            _events.TryWrite(new RemoteTeleportCancelledEvent(handle, "TeleportFailed"));
            var detail = failure.Reason;
            if (regionName is not null)
            {
                detail = detail.Replace("[REGION_NAME]", regionName, StringComparison.Ordinal);
            }

            var refusal = new RemoteTeleportException("RemoteTeleportFailed", detail)
            {
                AlertId = alert?.Message,
                RegionName = regionName,
                RefusedRating = rating,
                AlertParameters = alert?.ExtraParameters ?? string.Empty,
            };
            if (refusal.IsRegionFull)
            {
                _events.TryWrite(new TeleportRegionFullEvent(handle, regionName));
            }

            completion?.TrySetException(refusal);
        }

        /// <summary>Reopens the movement gate when an announced teleport nobody waits for neither finished nor failed.</summary>
        private void ExpireAnnouncedTeleport()
        {
            if (_teleportMoving == false
                || Volatile.Read(ref _teleportPending) != 0
                || Now - _teleportMovingSince < s_teleportExpiry)
            {
                return;
            }

            _teleportMoving = false;
            _events.TryWrite(new RemoteTeleportCancelledEvent(0, "TeleportExpired"));
        }

        private static string? TeleportAlertValue(IReadOnlyDictionary<string, string> parameters, string name) =>
            parameters.GetValueOrDefault(name) is { Length: > 0 } text ? text : null;
    }
}
