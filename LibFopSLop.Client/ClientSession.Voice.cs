using System.Text;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    /// <summary>
    /// Published for the EventQueueGet <c>RequiredVoiceVersion</c> message. The simulator states the
    /// voice server type and the minimum voice-server major version it requires
    /// (llvoiceclient.cpp:964-1010, LLViewerRequiredVoiceVersion); the official viewer compares it
    /// against the linked voice client and alerts on a mismatch. This client has no voice transport,
    /// so the event is informational: a consumer can detect regions that require a newer voice client
    /// instead of silently missing voice.
    /// </summary>
    public sealed record RequiredVoiceVersionEvent(string VoiceServerType, int MajorVersion) : ClientEvent;

    /// <summary>
    /// A ProvisionVoiceAccountRequest result: the answer SDP and the opaque viewer_session on success, or the HTTP
    /// status and error text (409 channel full, 401 channel locked).
    /// </summary>
    public sealed record VoiceProvisionResult(int Status, string? AnswerSdp, LlsdXml.Value? ViewerSession, string? Error)
    {
        public bool Succeeded => AnswerSdp is not null && ViewerSession is not null;
    }

    /// <summary>The spatial voice channel for the agent's position: whether voice is allowed and the parcel id for a parcel channel.</summary>
    public sealed record VoiceSpatialChannel(bool Enabled, int? ParcelLocalId, string Kind);

    /// <summary>A local ICE candidate to trickle through VoiceSignalingRequest.</summary>
    public sealed record VoiceIceCandidate(string SdpMid, int SdpMLineIndex, string Candidate);

    internal sealed partial class ClientSession
    {
        internal const string WebRtcVoiceServerType = "webrtc";

        /// <summary>
        /// ProvisionVoiceAccountRequest with an SDP offer (llvoicewebrtc.cpp:3017-3110 spatial, 3820-3890 ad-hoc). The
        /// region answers with <c>jsep</c> {type answer, sdp} and an opaque <c>viewer_session</c> that every later
        /// signaling and the logout break must echo. 409 means the channel is full, 401 that it is locked.
        /// </summary>
        internal async Task<VoiceProvisionResult> ProvisionVoiceAsync(
            string offerSdp,
            string channelType,
            int? parcelLocalId,
            string? channelId,
            string? credentials,
            CancellationToken token,
            ulong regionHandle = 0)
        {
            var fields = new Dictionary<string, LlsdXml.Value>
            {
                ["jsep"] = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                {
                    ["type"] = new LlsdXml.Scalar<string>("offer"),
                    ["sdp"] = new LlsdXml.Scalar<string>(offerSdp),
                }),
                ["channel_type"] = new LlsdXml.Scalar<string>(channelType),
                ["voice_server_type"] = new LlsdXml.Scalar<string>(WebRtcVoiceServerType),
            };
            if (parcelLocalId is { } parcel)
            {
                fields["parcel_local_id"] = new LlsdXml.Scalar<int>(parcel);
            }

            if (channelId is not null)
            {
                fields["channel"] = new LlsdXml.Scalar<string>(channelId);
            }

            if (credentials is not null)
            {
                fields["credentials"] = new LlsdXml.Scalar<string>(credentials);
            }

            var response = await SendVoiceCapabilityAsync("ProvisionVoiceAccountRequest", fields, regionHandle, token).ConfigureAwait(false);
            if (response.Status is < 200 or >= 300)
            {
                return new VoiceProvisionResult(response.Status, null, null, response.ReadText());
            }

            var body = response.ReadLlsdXml() as LlsdXml.Map;
            var session = body?.Entries.GetValueOrDefault("viewer_session");
            var jsep = body?.Entries.GetValueOrDefault("jsep") as LlsdXml.Map;
            var type = jsep?.Entries.GetValueOrDefault("type") is LlsdXml.Scalar<string> { Data: var jsepType } ? jsepType : null;
            var sdp = jsep?.Entries.GetValueOrDefault("sdp") is LlsdXml.Scalar<string> { Data: var answer } ? answer : null;
            return type == "answer" && sdp is not null && session is not null
                ? new VoiceProvisionResult(response.Status, sdp, session, null)
                : new VoiceProvisionResult(response.Status, null, null, "The provision reply had no answer SDP or viewer_session.");
        }

        /// <summary>
        /// VoiceSignalingRequest: trickles local candidates (<c>candidates</c> [{sdpMid, sdpMLineIndex, candidate}]) or,
        /// with none, the end-of-candidates marker <c>candidate</c> {completed: true} (llvoicewebrtc.cpp:2716-2790).
        /// </summary>
        internal async Task<int> SendVoiceSignalingAsync(LlsdXml.Value viewerSession, IReadOnlyList<VoiceIceCandidate> candidates, CancellationToken token, ulong regionHandle = 0)
        {
            var fields = new Dictionary<string, LlsdXml.Value>
            {
                ["viewer_session"] = viewerSession,
                ["voice_server_type"] = new LlsdXml.Scalar<string>(WebRtcVoiceServerType),
            };
            if (candidates.Count > 0)
            {
                fields["candidates"] = new LlsdXml.Array(candidates
                    .Select(candidate => (LlsdXml.Value)new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                    {
                        ["sdpMid"] = new LlsdXml.Scalar<string>(candidate.SdpMid),
                        ["sdpMLineIndex"] = new LlsdXml.Scalar<int>(candidate.SdpMLineIndex),
                        ["candidate"] = new LlsdXml.Scalar<string>(candidate.Candidate),
                    }))
                    .ToArray());
            }
            else
            {
                fields["candidate"] = new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
                {
                    ["completed"] = new LlsdXml.Scalar<bool>(true),
                });
            }

            var response = await SendVoiceCapabilityAsync("VoiceSignalingRequest", fields, regionHandle, token).ConfigureAwait(false);
            return response.Status;
        }

        /// <summary>The courtesy logout: ProvisionVoiceAccountRequest {logout: true, viewer_session} (llvoicewebrtc.cpp:2944-2985).</summary>
        internal async Task<int> BreakVoiceConnectionAsync(LlsdXml.Value viewerSession, CancellationToken token, ulong regionHandle = 0)
        {
            var fields = new Dictionary<string, LlsdXml.Value>
            {
                ["logout"] = new LlsdXml.Scalar<bool>(true),
                ["viewer_session"] = viewerSession,
                ["voice_server_type"] = new LlsdXml.Scalar<string>(WebRtcVoiceServerType),
            };
            var response = await SendVoiceCapabilityAsync("ProvisionVoiceAccountRequest", fields, regionHandle, token).ConfigureAwait(false);
            return response.Status;
        }

        private const uint ParcelFlagAllowVoice = 1u << 29;
        private const uint ParcelFlagUseEstateVoice = 1u << 30;

        /// <summary>
        /// The spatial channel the official viewer would join (llvoicewebrtc.cpp:710-750): none when the region or the
        /// agent's parcel disallows voice, the parcel channel when the parcel allows voice without the estate channel,
        /// otherwise the estate channel (no parcel id).
        /// </summary>
        internal VoiceSpatialChannel ResolveSpatialChannel()
        {
            var regionFlags = RegionEstateState(0)?.Flags;
            if (regionFlags is { } flags && (flags & RegionFlagAllowVoice) == 0)
            {
                return new VoiceSpatialChannel(false, null, "RegionVoiceDisabled");
            }

            if (CurrentParcel is { LocalId: > 0 } parcel)
            {
                if ((parcel.ParcelFlags & ParcelFlagAllowVoice) == 0)
                {
                    return new VoiceSpatialChannel(false, null, "ParcelVoiceDisabled");
                }

                if ((parcel.ParcelFlags & ParcelFlagUseEstateVoice) == 0)
                {
                    return new VoiceSpatialChannel(true, parcel.LocalId, "Parcel");
                }
            }

            return new VoiceSpatialChannel(true, null, "Estate");
        }

        /// <summary>
        /// Sends a voice capability to <paramref name="regionHandle"/>: the agent's region (0 or its handle) or a neighbour
        /// whose child seed is established. Each spatial connection talks to its own region's voice server
        /// (LLVoiceWebRTCSpatialConnection::requestVoiceConnection uses getRegionFromID(mRegionID)).
        /// </summary>
        private Task<CapabilityResponse> SendVoiceCapabilityAsync(string name, Dictionary<string, LlsdXml.Value> fields, ulong regionHandle, CancellationToken token)
        {
            var body = Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(fields)));
            if (regionHandle != 0 && _login is { } login && regionHandle != login.RegionHandle)
            {
                if (_neighbors.TryGetValue(regionHandle, out var link) == false || link.Capabilities is not { } grants)
                {
                    throw new InvalidOperationException("The neighbouring region has no capabilities yet.");
                }

                var http = _services.CapabilitiesHttp ?? throw new InvalidOperationException("Capability HTTP is not configured.");
                return SendNeighborAsync(http, grants, name, body, link.LifetimeToken, token);
            }

            return SendCapabilityAsync(name, HttpMethod.Post, token, body, LlsdXml.MediaType, null, throwOnHttpFailure: false, refreshOnExpired: false);
        }

        private static async Task<CapabilityResponse> SendNeighborAsync(GridHttp http, RegionCapabilities grants, string name, byte[] body, CancellationToken lifetime, CancellationToken token)
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime, token);
            return await http.SendCapabilityAsync(grants, name, HttpMethod.Post, cancel.Token, body, LlsdXml.MediaType, null, false, false, null).ConfigureAwait(false);
        }

        /// <summary>The handle of the region the agent is in, or 0 before entry.</summary>
        internal ulong VoiceActiveRegionHandle => _login is { } login && _ready ? login.RegionHandle : 0;

        /// <summary>
        /// updateNeighboringRegions (llvoicewebrtc.cpp:801-829) for estate voice: the agent's region plus every neighbour
        /// that holds a point 100 m (2 x MAX_AUDIO_DIST) from <paramref name="globalX"/>,<paramref name="globalY"/> in the
        /// eight compass directions, kept only when its seed is up and its features name the "webrtc" voice server
        /// (isRegionWebRTCEnabled, :2380-2400). Regions are treated as 256 m squares.
        /// </summary>
        internal void CollectVoiceRegions(double globalX, double globalY, List<ulong> target)
        {
            target.Clear();
            var active = VoiceActiveRegionHandle;
            if (active == 0)
            {
                return;
            }

            target.Add(active);
            ReadOnlySpan<(double X, double Y)> directions =
            [
                (0, 1), (0.707, 0.707), (1, 0), (0.707, -0.707), (0, -1), (-0.707, -0.707), (-1, 0), (-0.707, 0.707),
            ];
            foreach (var (dx, dy) in directions)
            {
                var x = globalX + 100 * dx;
                var y = globalY + 100 * dy;
                if (x < 0 || y < 0)
                {
                    continue;
                }

                var handle = ((ulong)((uint)x & ~255u) << 32) | ((uint)y & ~255u);
                if (handle == active || target.Contains(handle))
                {
                    continue;
                }

                if (_neighbors.TryGetValue(handle, out var link)
                    && link.Capabilities is { } grants
                    && grants.Contains("ProvisionVoiceAccountRequest")
                    && string.Equals(link.SimulatorFeatures?.VoiceServerType, WebRtcVoiceServerType, StringComparison.Ordinal))
                {
                    target.Add(handle);
                }
            }
        }

        private void ObserveRequiredVoiceVersion(SimulatorQueueMessage message)
        {
            if (message.Body is not LlsdXml.Map body)
            {
                return;
            }

            // The official handler defaults the server type to "webrtc" when the field is missing or
            // empty and only reads major_version for the version comparison.
            var serverType = body.Entries.GetValueOrDefault("voice_server_type") is LlsdXml.Scalar<string> { Data: var type }
                && string.IsNullOrEmpty(type) == false
                    ? type
                    : "webrtc";
            var majorVersion = body.Entries.GetValueOrDefault("major_version") switch
            {
                LlsdXml.Scalar<int> number => number.Data,
                LlsdXml.Scalar<long> number => (int)number.Data,
                _ => 0,
            };
            _events.TryWrite(new RequiredVoiceVersionEvent(serverType, majorVersion));
        }
    }
}
