using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record CoarseLocationsUpdatedEvent(CoarseLocations Locations) : ClientEvent
    {
        /// <summary>True when the update arrived through EventQueueGet rather than the legacy UDP message.</summary>
        public bool FromEventQueue { get; init; }
    }

    /// <summary>
    /// The tracked friend's coarse position in grid-global metres, published when a CoarseLocationUpdate carries the
    /// prey index (LLViewerRegion::updateCoarseLocations calls LLAvatarTracker::setTrackedCoarseLocation).
    /// </summary>
    public sealed record FriendCoarseLocationEvent(Guid PreyId, ulong RegionHandle, double GlobalX, double GlobalY, double GlobalZ) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private const int MaximumCoarseLocations = 512;
        private CoarseLocations _coarseLocations = new(-1, -1, Array.Empty<CoarseAvatarLocation>());

        internal CoarseLocations CoarseLocations => Volatile.Read(ref _coarseLocations);

        private void ObserveCoarseLocations(Packet packet, ulong regionHandle)
        {
            if (SimMessages.TryReadCoarseLocations(packet.Body, MaximumCoarseLocations, out var locations) == false)
            {
                return;
            }

            ObserveCoarseLocationsLlsd(locations, regionHandle);
        }

        /// <summary>Applies CoarseLocationUpdate from either the UDP form or its EventQueueGet LLSD form.</summary>
        internal void ObserveCoarseLocationsLlsd(CoarseLocations locations, ulong regionHandle, bool fromEventQueue = false)
        {
            locations = locations with { RegionHandle = regionHandle };
            // The viewer keeps one map-avatar list per region; the public snapshot stays the active region's list while
            // neighbour updates are still published with their region handle.
            var active = _login?.RegionHandle ?? 0;
            if (regionHandle == 0 || active == 0 || regionHandle == active)
            {
                Volatile.Write(ref _coarseLocations, locations);
            }

            _events.TryWrite(new CoarseLocationsUpdatedEvent(locations) { FromEventQueue = fromEventQueue });
            if (locations.Prey is { } prey && prey.AgentId != Guid.Empty && locations.PreyGlobalPosition is { } global)
            {
                _events.TryWrite(new FriendCoarseLocationEvent(prey.AgentId, regionHandle, global.X, global.Y, global.Z));
            }
        }
    }
}
