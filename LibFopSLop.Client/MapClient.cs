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
