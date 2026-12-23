namespace LibFopSLop.Client
{
    /// <summary>Teleport flags from llteleportflags.h used by the lure path.</summary>
    public static class TeleportFlags
    {
        public const uint ViaLure = 0x4;
        public const uint ViaGodlikeLure = 0x100;
        public const uint DisableCancel = 0x800;
    }

    public sealed class TeleportClient
    {
        private readonly SecondLifeClient _client;

        internal TeleportClient(SecondLifeClient client)
        {
            _client = client;
        }

        private ClientSession GetConnectedSession()
        {
            return _client.GetConnectedSession();
        }

        /// <summary>Cancels an in-progress teleport, including one started by a simulator TeleportStart.</summary>
        public Task CancelAsync(CancellationToken cancellationToken = default)
        {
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
        /// Requests a teleport to another region's handle and position, then waits for the simulator handoff.
        /// Cancellation sends TeleportCancel; the call fails rather than returning without a completed handoff.
        /// </summary>
        public Task<RegionEnteredEvent> ToRegionAsync(ulong regionHandle, System.Numerics.Vector3 position, System.Numerics.Vector3 lookAt, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(regionHandle, 0UL);
            _client.Rlv.DemandTeleportToLocation();
            return GetConnectedSession().TeleportToRegionAsync(regionHandle, position, lookAt, cancellationToken);
        }
        /// <summary>Teleports by landmark asset; an empty id is the viewer's teleport-home form.</summary>
        public Task<RegionEnteredEvent> ToLandmarkAsync(Guid landmarkId, CancellationToken cancellationToken = default)
        {
            _client.Rlv.DemandTeleportToLandmark(landmarkId);
            return GetConnectedSession().TeleportToLandmarkAsync(landmarkId, cancellationToken);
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
            if ((teleportFlags & TeleportFlags.ViaGodlikeLure) == 0)
            {
                // A summons from grid staff is not the user's choice, so no restriction applies to it
                _client.Rlv.DemandTeleportToLure(lureId);
            }

            return GetConnectedSession().TeleportToLureAsync(lureId, teleportFlags, cancellationToken);
        }

        /// <summary>Declines an observed offer. Accepting it requires teleport support.</summary>
        public Task DeclineOfferAsync(Guid transactionId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(transactionId, Guid.Empty);
            return GetConnectedSession().DeclineTeleportOfferAsync(transactionId, cancellationToken);
        }
    }
}
