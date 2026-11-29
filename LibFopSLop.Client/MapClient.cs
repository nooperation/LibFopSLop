using System.Text;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Client
{
    public sealed record MapRegion(ushort X, ushort Y, string Name, byte Access, uint Flags, byte WaterHeight, byte Agents, Guid ImageId)
    {
        private const uint RegionWidth = 256;
        public ulong RegionHandle => ((ulong)X * RegionWidth << 32) | ((ulong)Y * RegionWidth);
        public bool Exists => Access != byte.MaxValue && Name.Length != 0;
    }

    /// <summary>One map layer row: global X/Y in metres plus the type-specific extra values and name.</summary>
    public sealed record MapItem(uint X, uint Y, Guid Id, int Extra, int Extra2, string Name);

    /// <summary>Published whenever the simulator answers a map item request.</summary>
    public sealed record MapItemsEvent(uint ItemType, IReadOnlyList<MapItem> Items) : ClientEvent;

    /// <summary>Map item layer types from the viewer map layers (indra_constants.h).</summary>
    public static class MapItemType
    {
        public const uint Telehub = 0x01;
        public const uint PgEvent = 0x02;
        public const uint MatureEvent = 0x03;
        public const uint AgentLocations = 0x06;
        public const uint LandForSale = 0x07;
        public const uint Classified = 0x08;
        public const uint AdultEvent = 0x09;
        public const uint LandForSaleAdult = 0x0A;
    }
    public sealed record MapRegionsEvent(Guid AgentId, uint Flags, IReadOnlyList<MapRegion> Regions) : ClientEvent;
    public sealed record MapRegionLookupUnconfirmedEvent(string Name, string Code) : ClientEvent;

    public sealed class MapException : Exception
    {
        public MapException(string code) : base(code)
        {
            Code = code;
        }

        public string Code { get; }
    }

    public sealed class MapClient
    {
        private readonly SecondLifeClient _client;

        internal MapClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>
        /// Requests one map layer (telehubs, events, land for sale, classifieds or agent locations). The region handle only
        /// matters for <see cref="MapItemType.AgentLocations"/>; the viewer documents the other layers as grid-wide queries.
        /// </summary>
        public async Task<IReadOnlyList<MapItem>> GetItemsAsync(ulong regionHandle, uint itemType,
            CancellationToken cancellationToken = default)
        {
            var rows = await _client.GetConnectedSession().RequestMapItemsAsync(regionHandle, itemType, cancellationToken).ConfigureAwait(false);
            return rows.Select(row => new MapItem(row.X, row.Y, row.Id, row.Extra, row.Extra2, row.Name)).ToArray();
        }
        /// <summary>Loads a world-map rectangle in region-width grid units through MapBlockRequest.</summary>
        public Task<IReadOnlyList<MapRegion>> GetRegionsAsync(ushort minX, ushort minY, ushort maxX, ushort maxY,
            CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetMapBlockAsync(minX, minY, maxX, maxY,
                () => _client.Subscribe<MapRegionsEvent>(), cancellationToken);
        }

        /// <summary>
        /// Checks whether a region handle exists using the viewer's null-sim MapBlockRequest mode. Returns the row when
        /// the region exists and null for an explicit null-sim or empty reply.
        /// </summary>
        public Task<MapRegion?> GetRegionByHandleAsync(ulong regionHandle, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetMapRegionByHandleAsync(regionHandle,
                () => _client.Subscribe<MapRegionsEvent>(), cancellationToken);
        }

        /// <summary>Latest coarse map-avatar picture; it excludes you and your tracked target, and is empty until the first update.</summary>
        public CoarseLocations CoarseLocations => _client.GetConnectedSession().CoarseLocations;
        /// <summary>Resolves one plain-text region name through ordinary viewer map requests. Missing or unmatched responses are unconfirmed, not an invented not-found result.</summary>
        public Task<MapRegion> GetRegionAsync(string name, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            name = name.Trim();
            if (name.Any(char.IsControl) == true)
            {
                throw new ArgumentException("Region names cannot contain control characters.", nameof(name));
            }

            const int MaximumNameBytes = byte.MaxValue - 1;
            try
            {
                ArgumentOutOfRangeException.ThrowIfGreaterThan(new UTF8Encoding(false, true).GetByteCount(name), MaximumNameBytes, nameof(name));
            }
            catch (EncoderFallbackException)
            {
                throw new ArgumentException("Region names must contain valid Unicode.", nameof(name));
            }

            return _client.GetConnectedSession().GetMapRegionAsync(name, () => _client.Subscribe<MapRegionsEvent>(), cancellationToken);
        }
    }
}
