using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    public sealed class CapabilitiesClient
    {
        private readonly SecondLifeClient _client;

        internal CapabilitiesClient(SecondLifeClient client)
        {
            _client = client;
        }

        private ClientSession GetConnectedSession()
        {
            return _client.GetConnectedSession();
        }

        /// <summary>Lists the initial region's usable grants, without exposing their URLs.</summary>
        public IReadOnlyList<string> GetGranted()
        {
            return GetConnectedSession().GetGrantedCapabilities();
        }

        /// <summary>Sends one request to a granted capability. The event queue is reserved for the session.</summary>
        public Task<CapabilityResponse> SendAsync(string name, HttpMethod method, CancellationToken cancellationToken = default,
            ReadOnlyMemory<byte>? body = null, string? contentType = null, string? resource = null)
        {
            if (name is "EventQueueGet" or "SetDisplayName")
            {
                throw new ArgumentException("This capability is managed by the session.", nameof(name));
            }

            return GetConnectedSession().SendCapabilityAsync(name, method, cancellationToken, body, contentType, resource);
        }
    }
}
