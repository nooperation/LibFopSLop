using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record CoarseLocationsUpdatedEvent(CoarseLocations Locations) : ClientEvent;

    internal sealed partial class ClientSession
    {
        private const int MaximumCoarseLocations = 512;
        private CoarseLocations _coarseLocations = new(-1, -1, Array.Empty<CoarseAvatarLocation>());

        internal CoarseLocations CoarseLocations => Volatile.Read(ref _coarseLocations);

        private void ObserveCoarseLocations(Packet packet)
        {
            if (SimMessages.TryReadCoarseLocations(packet.Body, MaximumCoarseLocations, out var locations) == false)
            {
                return;
            }

            ObserveCoarseLocationsLlsd(locations);
        }

        /// <summary>Applies CoarseLocationUpdate from either the UDP form or its EventQueueGet LLSD form.</summary>
        internal void ObserveCoarseLocationsLlsd(CoarseLocations locations)
        {
            Volatile.Write(ref _coarseLocations, locations);
            _events.TryWrite(new CoarseLocationsUpdatedEvent(locations));
        }
    }
}