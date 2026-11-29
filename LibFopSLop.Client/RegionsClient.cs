namespace LibFopSLop.Client
{
    /// <summary>The region the agent is currently in.</summary>
    public sealed record CurrentRegion(ulong Handle, string Name, ulong Flags)
    {
        /// <summary>The simulator region UUID from RegionHandshake RegionInfo2, or empty when the simulator omits it.</summary>
        public Guid RegionId { get; init; }

        /// <summary>Object capacity last supplied by SimStats, or zero before the first sample.</summary>
        public uint ObjectCapacity { get; init; }

        /// <summary>Region access code from the handshake or latest RegionInfo.</summary>
        public byte SimAccess { get; init; }

        /// <summary>Water height from the handshake or latest RegionInfo.</summary>
        public float WaterHeight { get; init; }

        /// <summary>Billable factor from the handshake or latest RegionInfo.</summary>
        public float BillableFactor { get; init; }
    }

    /// <summary>Region-level state: the active region, its neighbours, and the values the simulator publishes.</summary>
    public sealed class RegionsClient
    {
        private readonly SecondLifeClient _client;

        internal RegionsClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>
        /// Computes the handle of the region containing a grid-global X/Y, matching the viewer's
        /// <c>to_region_handle</c> (llregionhandle.h:40-64). Use it to derive <see cref="ObjectCreation.RegionHandle"/>
        /// from a global create-ray endpoint.
        /// </summary>
        public static ulong HandleFromGlobal(double globalX, double globalY)
        {
            if (globalX < 0 || globalY < 0 || double.IsFinite(globalX) == false || double.IsFinite(globalY) == false)
            {
                throw new ArgumentOutOfRangeException(nameof(globalX), "Grid-global coordinates must be finite and non-negative.");
            }

            var x = (uint)globalX;
            x -= x % 256u;
            var y = (uint)globalY;
            y -= y % 256u;
            return ((ulong)x << 32) | y;
        }
        /// <summary>The active region, or null before region entry.</summary>
        public CurrentRegion? Current => _client.GetConnectedSession().CurrentRegion;

        /// <summary>Announced neighbour regions by handle; each one has its own circuit and handshake.</summary>
        public IReadOnlyList<ulong> Neighbors => _client.GetConnectedSession().NeighborRegions;

        /// <summary>
        /// Resolves a region UUID to its handle through the landmark path. A null id returns zero, the active region and
        /// replies from the last ten minutes resolve locally, and one request is shared by concurrent callers.
        /// </summary>
        public Task<ulong> GetHandleAsync(Guid regionId, CancellationToken cancellationToken = default)
        {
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