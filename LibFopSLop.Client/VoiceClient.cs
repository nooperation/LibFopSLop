using LibFopSLop.Protocol;

namespace LibFopSLop.Client
{
    /// <summary>
    /// WebRTC voice signaling over the region capabilities (llvoicewebrtc.cpp). The media transport (ICE, DTLS, SRTP,
    /// SCTP) lives in LibFopSLop.WebRtc; this wrapper only carries SDP and candidates to the voice server.
    /// </summary>
    public sealed class VoiceClient
    {
        private readonly SecondLifeClient _client;

        internal VoiceClient(SecondLifeClient client)
        {
            _client = client;
        }

        /// <summary>The spatial (parcel or estate) channel of the agent's region: channel_type "local".</summary>
        public Task<VoiceProvisionResult> ProvisionLocalAsync(string offerSdp, int? parcelLocalId, CancellationToken token = default)
        {
            return _client.GetConnectedSession().ProvisionVoiceAsync(offerSdp, "local", parcelLocalId, null, null, token);
        }

        /// <summary>
        /// The spatial channel on a given region's voice server (estate voice also connects to neighbouring regions); 0 is the
        /// agent's region. Fails with an InvalidOperationException when the neighbour's seed is not up.
        /// </summary>
        public Task<VoiceProvisionResult> ProvisionRegionAsync(string offerSdp, ulong regionHandle, int? parcelLocalId, CancellationToken token = default)
        {
            return _client.GetConnectedSession().ProvisionVoiceAsync(offerSdp, "local", parcelLocalId, null, null, token, regionHandle);
        }

        /// <summary>The agent's region handle, or 0 before entry.</summary>
        public ulong ActiveRegionHandle => _client.GetConnectedSessionOrNull()?.VoiceActiveRegionHandle ?? 0;

        /// <summary>Fills <paramref name="target"/> with the regions estate voice connects to around a global position (agent's region first).</summary>
        public void CollectRegions(double globalX, double globalY, List<ulong> target)
        {
            if (_client.GetConnectedSessionOrNull() is { } session)
            {
                session.CollectVoiceRegions(globalX, globalY, target);
            }
            else
            {
                target.Clear();
            }
        }

        /// <summary>The spatial channel for the agent's current region and parcel (parcel, estate, or disabled).</summary>
        public VoiceSpatialChannel SpatialChannel => _client.GetConnectedSession().ResolveSpatialChannel();

        /// <summary>
        /// Provisions the spatial channel the official viewer would pick; returns a 403-style failure without a request
        /// when the region or parcel disallows voice.
        /// </summary>
        public Task<VoiceProvisionResult> ProvisionSpatialAsync(string offerSdp, CancellationToken token = default)
        {
            var channel = SpatialChannel;
            return channel.Enabled
                ? ProvisionLocalAsync(offerSdp, channel.ParcelLocalId, token)
                : Task.FromResult(new VoiceProvisionResult(0, null, null, channel.Kind));
        }

        /// <summary>An ad-hoc or group call channel: channel_type "multiagent" with the channel id and credentials from the chat session.</summary>
        public Task<VoiceProvisionResult> ProvisionMultiAgentAsync(string offerSdp, string channelId, string credentials, CancellationToken token = default, ulong regionHandle = 0)
        {
            return _client.GetConnectedSession().ProvisionVoiceAsync(offerSdp, "multiagent", null, channelId, credentials, token, regionHandle);
        }

        /// <summary>Trickles local candidates; an empty list sends the completed marker. Returns the HTTP status.</summary>
        public Task<int> SendCandidatesAsync(LlsdXml.Value viewerSession, IReadOnlyList<VoiceIceCandidate> candidates, CancellationToken token = default, ulong regionHandle = 0)
        {
            return _client.GetConnectedSession().SendVoiceSignalingAsync(viewerSession, candidates, token, regionHandle);
        }

        /// <summary>Asks the server to drop the connection (logout courtesy). Returns the HTTP status.</summary>
        public Task<int> BreakAsync(LlsdXml.Value viewerSession, CancellationToken token = default, ulong regionHandle = 0)
        {
            return _client.GetConnectedSession().BreakVoiceConnectionAsync(viewerSession, token, regionHandle);
        }
    }
}
