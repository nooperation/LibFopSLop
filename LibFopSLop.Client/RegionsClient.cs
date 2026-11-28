namespace LibFopSLop.Client
{
    /// <summary>The region the agent is currently in.</summary>
    public sealed record CurrentRegion(ulong Handle, string Name, ulong Flags)
    {
        /// <summary>The simulator region UUID from RegionHandshake RegionInfo2, or empty when the simulator omits it.</summary>
        public Guid RegionId { get; init; }
    }

    /// <summary>Region-level state: the active region, its neighbours, and the values the simulator publishes.</summary>
    public sealed class RegionsClient
    {
        private readonly SecondLifeClient _client;

        internal RegionsClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>The active region, or null before region entry.</summary>
        public CurrentRegion? Current => _client.GetConnectedSession().CurrentRegion;

        /// <summary>Announced neighbour regions by handle; each one has its own circuit and handshake.</summary>
        public IReadOnlyList<ulong> Neighbors => _client.GetConnectedSession().NeighborRegions;

        /// <summary>Resolves a region UUID to its region handle through RegionHandleRequest (the viewer landmark path).</summary>
        public Task<ulong> GetHandleAsync(Guid regionId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfEqual(regionId, Guid.Empty);
            return _client.GetConnectedSession().GetRegionHandleAsync(regionId, cancellationToken);
        }
        /// <summary>
        /// The region handshake snapshot: sim owner, estate-manager flag, water height, colo and product strings, and the
        /// protocol bits. Optional blocks the simulator omits stay null.
        /// </summary>
        public Protocol.Wire.SimRegionHandshake? Handshake => _client.GetConnectedSession().Handshake;

        /// <summary>The last economy values the region published, or null before the first EconomyData.</summary>
        public RegionEconomy? Economy => _client.GetConnectedSession().Economy;

        /// <summary>The region telehub, or null when the region has none or has not reported one.</summary>
        public RegionTelehub? Telehub => _client.GetConnectedSession().Telehub;

        /// <summary>The last health percentage the simulator published (HealthMessage), or null before the first one.</summary>
        public float? Health => _client.GetConnectedSession().Health;

        /// <summary>True while the simulator reports the agent as frozen (ViewerFrozenMessage).</summary>
        public bool IsFrozen => _client.GetConnectedSession().IsFrozen;
    }
}