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

    internal sealed partial class ClientSession
    {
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
