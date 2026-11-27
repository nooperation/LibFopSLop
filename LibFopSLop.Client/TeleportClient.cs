namespace LibFopSLop.Client
{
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

        public Task RequestFromAsync(Guid resident, string text, CancellationToken cancellationToken = default)
        {
            ChatClient.ValidateResidentMessage(resident, text, 1023);
            return GetConnectedSession().SendTeleportMessageAsync(resident, text, cancellationToken);
        }

        /// <summary>Queues a normal teleport offer to the current location. Text is sent as supplied.</summary>
        public Task OfferAsync(Guid resident, string text, CancellationToken cancellationToken = default)
        {
            ChatClient.ValidateResidentMessage(resident, text, 254);
            return GetConnectedSession().OfferTeleportAsync(resident, text, cancellationToken);
        }

        /// <summary>
        /// Requests a teleport to another region's handle and position, then waits for the simulator handoff.
        /// Cancellation sends TeleportCancel; the call fails rather than returning without a completed handoff.
        /// </summary>
        public Task<RegionEnteredEvent> ToRegionAsync(ulong regionHandle, System.Numerics.Vector3 position,
            System.Numerics.Vector3 lookAt, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(regionHandle, 0UL);
            return GetConnectedSession().TeleportToRegionAsync(regionHandle, position, lookAt, cancellationToken);
        }
        /// <summary>Teleports by landmark asset; the destination handle is unknown until the simulator finishes.</summary>
        public Task<RegionEnteredEvent> ToLandmarkAsync(Guid landmarkId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(landmarkId, Guid.Empty);
            return GetConnectedSession().TeleportToLandmarkAsync(landmarkId, cancellationToken);
        }

        /// <summary>Accepts a lure. TeleportFlags is a legacy field the simulator derives itself, so 0 is normal.</summary>
        public Task<RegionEnteredEvent> ToLureAsync(Guid lureId, uint teleportFlags = 0, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(lureId, Guid.Empty);
            return GetConnectedSession().TeleportToLureAsync(lureId, teleportFlags, cancellationToken);
        }

        /// <summary>
        /// Teleports by destination region UUID using the template's TeleportRequest. The viewer checkout has no send path for
        /// that message, so prefer <see cref="ToRegionAsync"/> unless a handle is unavailable.
        /// </summary>
        public Task<RegionEnteredEvent> ToRegionIdAsync(Guid regionId, System.Numerics.Vector3 position,
            System.Numerics.Vector3 lookAt, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(regionId, Guid.Empty);
            return GetConnectedSession().TeleportToRegionIdAsync(regionId, position, lookAt, cancellationToken);
        }

        /// <summary>Declines an observed offer. Accepting it requires teleport support.</summary>
        public Task DeclineOfferAsync(Guid transactionId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(transactionId, Guid.Empty);
            return GetConnectedSession().DeclineTeleportOfferAsync(transactionId, cancellationToken);
        }
    }
}
