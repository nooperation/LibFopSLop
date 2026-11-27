using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    public sealed record SimulatorFeaturesReceivedEvent(SimulatorFeatures Features) : ClientEvent;

    public sealed record SimulatorFeaturesUnavailableEvent(string Code) : ClientEvent;

    public sealed class FeaturesClient
    {
        private readonly SecondLifeClient _client;

        internal FeaturesClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>Latest parsed region features, or null before arrival or when the region does not provide them.</summary>
        public SimulatorFeatures? Current
        {
            get
            {
                return _client.GetConnectedSession().GetRegionFeatures();
            }
        }

        /// <summary>Waits for the region feature document requested after the seed grant.</summary>
        public Task<SimulatorFeatures> GetAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().GetSimulatorFeaturesAsync(cancellationToken);
        }

        /// <summary>Refetches the region feature document and publishes the result.</summary>
        public Task<SimulatorFeatures> RefreshAsync(CancellationToken cancellationToken = default)
        {
            return _client.GetConnectedSession().RefreshSimulatorFeaturesAsync(cancellationToken);
        }
    }
}
