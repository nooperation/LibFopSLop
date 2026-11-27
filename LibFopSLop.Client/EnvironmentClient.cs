using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    public sealed class EnvironmentClient
    {
        private readonly SecondLifeClient _client;

        internal EnvironmentClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>Reads the region's environment document through the ExtEnvironment capability.</summary>
        public Task<EnvironmentSettings> GetRegionAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetRegionEnvironmentAsync(cancellationToken);
        }

        /// <summary>Reads one parcel's environment document, which may inherit from the region.</summary>
        public Task<EnvironmentSettings> GetParcelAsync(int parcelId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(parcelId);
            return _client.GetConnectedSession().GetParcelEnvironmentAsync(parcelId, cancellationToken);
        }
    }
}
