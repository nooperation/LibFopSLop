namespace LibFopSLop.Client
{
    /// <summary>Teleport flags from llteleportflags.h used by the lure path.</summary>
    public static class TeleportFlags
    {
        public const uint ViaLure = 0x4;
        public const uint ViaGodlikeLure = 0x100;
        public const uint DisableCancel = 0x800;
        public const uint WithinRegion = 0x20000;
    }

    public sealed class TeleportClient
    {
        private readonly SecondLifeClient _client;
        private int _forced;
        private int _requestCount;
        private volatile TeleportRequest? _last;

        /// <summary>A teleport as it was asked for: the RLV check, which must pass each time, and the request itself.</summary>
        private sealed record TeleportRequest(Action Demand, Func<ClientSession, CancellationToken, Task<RegionEnteredEvent>> Send);

        internal TeleportClient(SecondLifeClient client)
        {
            _client = client;
        }

        private ClientSession GetConnectedSession()
        {
            return _client.GetConnectedSession();
        }

        /// <summary>
        /// Whether the teleport under way is one an RLV script forced, which the user may not call off. The simulator marks
        /// the ones it does not allow to be cancelled with <see cref="TeleportFlags.DisableCancel"/> in its events.
        /// </summary>
        public bool IsForced => Volatile.Read(ref _forced) != 0;

        /// <summary>Counts the teleports asked for, without the repeats of <see cref="TryAgainAsync"/>.</summary>
        public int RequestCount => Volatile.Read(ref _requestCount);

        /// <summary>Whether <see cref="TryAgainAsync"/> has a teleport to repeat. One an RLV script forced is not repeated.</summary>
        public bool CanTryAgain => _last is not null;

        /// <summary>Repeats the last teleport asked for, to the same place, for one that failed because the region was full.</summary>
        public Task<RegionEnteredEvent> TryAgainAsync(CancellationToken cancellationToken = default)
        {
            var last = _last ?? throw new InvalidOperationException("There is no teleport to repeat.");
            last.Demand();
            return SendAsync(last, cancellationToken);
        }

        /// <summary>
        /// Cancels an in-progress teleport, including one started by a simulator TeleportStart. The call that started it
        /// fails with <see cref="RemoteTeleportException.Cancelled"/>. One an RLV script forced is not cancelled.
        /// </summary>
        public Task CancelAsync(CancellationToken cancellationToken = default)
        {
            if (IsForced)
            {
                _client.Rlv.DemandCancelTeleport();
            }

            return GetConnectedSession().CancelPendingTeleportAsync(cancellationToken);
        }

        public Task RequestFromAsync(Guid resident, string text, CancellationToken cancellationToken = default)
        {
            ChatClient.ValidateResidentMessage(resident, text, 1023);
            return GetConnectedSession().SendTeleportMessageAsync(resident, text, cancellationToken);
        }

        /// <summary>
        /// Queues a teleport offer to the current location. Like the viewer it appends a CRLF and the current SLURL to
        /// the supplied text.
        /// </summary>
        public Task OfferAsync(Guid resident, string text, CancellationToken cancellationToken = default)
        {
            ChatClient.ValidateResidentMessage(resident, text, 254);
            return GetConnectedSession().OfferTeleportAsync(resident, text, cancellationToken);
        }

        /// <summary>Sends every recipient in one StartLure, optionally appending the viewer's current-location SLURL.</summary>
        public Task OfferAsync(IReadOnlyList<Guid> residents, string text, bool appendSlurl = true, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(residents);
            if (residents.Count is 0 or > 250 || residents.Any(resident => resident == Guid.Empty))
            {
                throw new ArgumentException("Supply 1-250 non-empty recipient ids.", nameof(residents));
            }
            ArgumentNullException.ThrowIfNull(text);
            if (text.Contains('\0') == true || text.Length == 0)
            {
                throw new ArgumentException("Lure text cannot be empty or contain NUL.", nameof(text));
            }
            return GetConnectedSession().OfferTeleportAsync(residents, text, appendSlurl, cancellationToken);
        }

        /// <summary>
        /// Requests a teleport to a region's handle and position, then waits for the simulator handoff. A position in the
        /// region the agent is in works as well; RLV limits that one as a local teleport.
        /// Cancellation sends TeleportCancel; the call fails rather than returning without a completed handoff.
        /// </summary>
        public Task<RegionEnteredEvent> ToRegionAsync(ulong regionHandle, System.Numerics.Vector3 position, System.Numerics.Vector3 lookAt, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(regionHandle, 0UL);
            return RunAsync(
                () =>
                {
                    if (_client.GetActiveSessionOrNull()?.CurrentLocation?.RegionHandle == regionHandle)
                    {
                        _client.Rlv.DemandLocalTeleport(position);
                    }
                    else
                    {
                        _client.Rlv.DemandTeleportToLocation();
                    }
                },
                (session, token) => session.TeleportToRegionAsync(regionHandle, position, lookAt, token),
                cancellationToken);
        }

        /// <summary>Teleports by landmark asset; an empty id is the viewer's teleport-home form.</summary>
        public Task<RegionEnteredEvent> ToLandmarkAsync(Guid landmarkId, CancellationToken cancellationToken = default)
        {
            return RunAsync(
                () => _client.Rlv.DemandTeleportToLandmark(landmarkId),
                (session, token) => session.TeleportToLandmarkAsync(landmarkId, token),
                cancellationToken);
        }

        /// <summary>Accepts a normal lure with TELEPORT_FLAGS_VIA_LURE.</summary>
        public Task<RegionEnteredEvent> ToLureAsync(Guid lureId, CancellationToken cancellationToken = default)
        {
            return ToLureAsync(lureId, TeleportFlags.ViaLure, cancellationToken);
        }

        /// <summary>Accepts a godlike lure with the viewer's godlike-lure and disable-cancel flags.</summary>
        public Task<RegionEnteredEvent> ToGodlikeLureAsync(Guid lureId, CancellationToken cancellationToken = default)
        {
            return ToLureAsync(lureId, TeleportFlags.ViaGodlikeLure | TeleportFlags.DisableCancel, cancellationToken);
        }

        public Task<RegionEnteredEvent> ToLureAsync(Guid lureId, uint teleportFlags, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(lureId, Guid.Empty);
            return RunAsync(
                () =>
                {
                    if ((teleportFlags & TeleportFlags.ViaGodlikeLure) == 0)
                    {
                        // A summons from grid staff is not the user's choice, so no restriction applies to it
                        _client.Rlv.DemandTeleportToLure(lureId);
                    }
                },
                (session, token) => session.TeleportToLureAsync(lureId, teleportFlags, token),
                cancellationToken);
        }

        private Task<RegionEnteredEvent> RunAsync(Action demand, Func<ClientSession, CancellationToken, Task<RegionEnteredEvent>> send, CancellationToken cancellationToken)
        {
            demand();
            var request = new TeleportRequest(demand, send);
            _last = _client.Rlv.IsInForceCommand ? null : request;
            Interlocked.Increment(ref _requestCount);
            return SendAsync(request, cancellationToken);
        }

        private async Task<RegionEnteredEvent> SendAsync(TeleportRequest request, CancellationToken cancellationToken)
        {
            var session = GetConnectedSession();
            var forced = _client.Rlv.IsInForceCommand;
            if (forced)
            {
                Interlocked.Increment(ref _forced);
            }

            try
            {
                return await request.Send(session, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                if (forced)
                {
                    Interlocked.Decrement(ref _forced);
                }
            }
        }

        /// <summary>Declines an observed offer. Accepting it requires teleport support.</summary>
        public Task DeclineOfferAsync(Guid transactionId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(transactionId, Guid.Empty);
            return GetConnectedSession().DeclineTeleportOfferAsync(transactionId, cancellationToken);
        }
    }
}
