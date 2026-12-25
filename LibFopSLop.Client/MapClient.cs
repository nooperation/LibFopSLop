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
        /// <summary>A shorter text is looked up as a whole name.</summary>
        public const int ShortestRegionSearch = 3;

        private readonly SecondLifeClient _client;

        internal MapClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>
        /// Requests one map layer (telehubs, events, land for sale, classifieds or agent locations). The region handle only
        /// matters for <see cref="MapItemType.AgentLocations"/>; the viewer documents the other layers as grid-wide queries.
        /// </summary>
        public async Task<IReadOnlyList<MapItem>> GetItemsAsync(ulong regionHandle, uint itemType, CancellationToken cancellationToken = default)
        {
            var rows = await _client.GetConnectedSession().RequestMapItemsAsync(regionHandle, itemType, cancellationToken).ConfigureAwait(false);
            return rows.Select(row => new MapItem(row.X, row.Y, row.Id, row.Extra, row.Extra2, row.Name)).ToArray();
        }
        /// <summary>
        /// Requests the agent-location layer for many regions at once and collects every reply that
        /// arrives during <paramref name="window"/>. The protocol's MapItemReply identifies neither its
        /// region nor its request, so replies are matched by item type and each dot's global X/Y is
        /// enough to place it. This is how anonymous resident dots appear in regions the viewer has
        /// never connected to.
        /// </summary>
        public async Task<IReadOnlyList<MapItem>> GetAgentLocationsAsync(
            IReadOnlyList<ulong> regionHandles,
            TimeSpan window,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(regionHandles);
            if (regionHandles.Count == 0)
            {
                return [];
            }

            using var subscription = _client.Subscribe<MapItemsEvent>(capacity: 4096);
            var session = _client.GetConnectedSession();
            var first = true;
            foreach (var handle in regionHandles.Distinct())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (first == false)
                {
                    // The map item queue answers one region at a time. A short pause between
                    // requests keeps a large zoomed-out viewport from bursting the simulator.
                    await Task.Delay(TimeSpan.FromMilliseconds(15), cancellationToken).ConfigureAwait(false);
                }

                first = false;
                await session.SendMapItemRequestAsync(handle, MapItemType.AgentLocations, cancellationToken).ConfigureAwait(false);
            }

            var rows = new Dictionary<(uint X, uint Y, int Count), MapItem>();
            var maximum = window <= TimeSpan.Zero ? TimeSpan.FromSeconds(4) : window;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(maximum);
            var receivedAny = false;
            try
            {
                while (true)
                {
                    using var quiet = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
                    // Region replies normally arrive in a burst. Stop after a short silence so the
                    // map is not held for the whole window when every region has answered.
                    quiet.CancelAfter(receivedAny ? TimeSpan.FromMilliseconds(900) : TimeSpan.FromSeconds(4));
                    MapItemsEvent update;
                    try
                    {
                        update = await subscription.ReadAsync(quiet.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested == false)
                    {
                        break;
                    }

                    if (update.ItemType != MapItemType.AgentLocations)
                    {
                        continue;
                    }

                    receivedAny = true;
                    foreach (var item in update.Items)
                    {
                        if (item.Extra > 0)
                        {
                            rows[(item.X, item.Y, item.Extra)] = item;
                        }
                    }
                }
            }
            finally
            {
                deadline.Cancel();
            }

            return rows.Values.ToArray();
        }

        /// <summary>Loads a world-map rectangle in region-width grid units through MapBlockRequest.</summary>
        public Task<IReadOnlyList<MapRegion>> GetRegionsAsync(ushort minX, ushort minY, ushort maxX, ushort maxY, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetMapBlockAsync(minX, minY, maxX, maxY, () => _client.Subscribe<MapRegionsEvent>(), cancellationToken);
        }

        /// <summary>
        /// Loads every region in a viewport-sized rectangle. The simulator enforces a 64-region
        /// request limit, so the rectangle is split into 8 by 8 blocks and all replies are joined.
        /// </summary>
        public Task<IReadOnlyList<MapRegion>> GetRegionsInAreaAsync(ushort minX, ushort minY, ushort maxX, ushort maxY, CancellationToken cancellationToken = default)
        {
            if (minX > maxX || minY > maxY)
            {
                throw new ArgumentOutOfRangeException(nameof(minX), "The minimum grid coordinate must not exceed the maximum.");
            }

            const int BlockSize = 8;
            var areas = new List<ClientSession.MapBlockRequestArea>();
            for (var y = (int)minY; y <= maxY; y += BlockSize)
            {
                var blockMaxY = (ushort)Math.Min(y + BlockSize - 1, maxY);
                for (var x = (int)minX; x <= maxX; x += BlockSize)
                {
                    var blockMaxX = (ushort)Math.Min(x + BlockSize - 1, maxX);
                    areas.Add(new ClientSession.MapBlockRequestArea((ushort)x, (ushort)y, blockMaxX, blockMaxY));
                }
            }

            return _client.GetConnectedSession().GetMapBlocksAsync(areas, () => _client.Subscribe<MapRegionsEvent>(), cancellationToken);
        }

        /// <summary>
        /// Checks whether a region handle exists using the viewer's null-sim MapBlockRequest mode. Returns the row when
        /// the region exists and null for an explicit null-sim or empty reply.
        /// </summary>
        public Task<MapRegion?> GetRegionByHandleAsync(ulong regionHandle, CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetMapRegionByHandleAsync(regionHandle, () => _client.Subscribe<MapRegionsEvent>(), cancellationToken);
        }

        /// <summary>Latest coarse map-avatar picture; it excludes you and your tracked target, and is empty until the first update.</summary>
        public CoarseLocations CoarseLocations => _client.GetConnectedSession().CoarseLocations;
        /// <summary>
        /// The regions whose names begin with <paramref name="start"/>, by name. Like the viewer, a text of one or two characters
        /// asks for that very name only (LLFloaterWorldMap::onLocationCommit, llfloaterworldmap.cpp:1424). Empty when there is none.
        /// </summary>
        public Task<IReadOnlyList<MapRegion>> FindRegionsAsync(string start, CancellationToken cancellationToken = default)
        {
            start = CheckRegionName(start);
            return _client.GetConnectedSession().FindMapRegionsAsync(start, () => _client.Subscribe<MapRegionsEvent>(), cancellationToken);
        }

        /// <summary>Resolves one plain-text region name through ordinary viewer map requests. Missing or unmatched responses are unconfirmed, not an invented not-found result.</summary>
        public Task<MapRegion> GetRegionAsync(string name, CancellationToken cancellationToken = default)
        {
            name = CheckRegionName(name);
            return _client.GetConnectedSession().GetMapRegionAsync(name, () => _client.Subscribe<MapRegionsEvent>(), cancellationToken);
        }

        private static string CheckRegionName(string name)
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

            return name;
        }
    }
}
