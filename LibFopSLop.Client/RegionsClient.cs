namespace LibFopSLop.Client
{
    /// <summary>The region the agent is currently in.</summary>
    public sealed record CurrentRegion(ulong Handle, string Name, ulong Flags);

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

        /// <summary>The last economy values the region published, or null before the first EconomyData.</summary>
        public RegionEconomy? Economy => _client.GetConnectedSession().Economy;

        /// <summary>The region telehub, or null when the region has none or has not reported one.</summary>
        public RegionTelehub? Telehub => _client.GetConnectedSession().Telehub;
    }
}