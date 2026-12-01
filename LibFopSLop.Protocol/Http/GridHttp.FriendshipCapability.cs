namespace LibFopSLop.Protocol.Http
{
    public sealed partial class GridHttp
    {
        /// <summary>
        /// Accepts an offline friendship offer through the AcceptFriendship capability. The viewer only uses this form when
        /// the offer arrived offline: <c>POST &lt;cap&gt;?from=&lt;uuid&gt;&amp;agent_name="&lt;name&gt;"</c> with an empty
        /// LLSD body and a <c>{success}</c> answer (llviewermessage.cpp:163-205).
        /// </summary>
        public async Task<bool> AcceptOfflineFriendshipAsync(RegionCapabilities grants, Guid fromAgentId, string agentName, CancellationToken token)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(agentName);
            var resource = "?from=" + fromAgentId.ToString("D") + "&agent_name=" + Uri.EscapeDataString("\"" + agentName.Trim() + "\"");
            var response = await SendCapabilityAsync(grants, "AcceptFriendship", HttpMethod.Post, token, null, null, resource).ConfigureAwait(false);
            return Success(response);
        }

        /// <summary>
        /// Declines an offline friendship offer through the DeclineFriendship capability: <c>DELETE &lt;cap&gt;?from=&lt;uuid&gt;</c>
        /// (llviewermessage.cpp:208-250).
        /// </summary>
        public async Task<bool> DeclineOfflineFriendshipAsync(RegionCapabilities grants, Guid fromAgentId, CancellationToken token)
        {
            var resource = "?from=" + fromAgentId.ToString("D");
            var response = await SendCapabilityAsync(grants, "DeclineFriendship", HttpMethod.Delete, token, null, null, resource).ConfigureAwait(false);
            return Success(response);
        }

        private static bool Success(CapabilityResponse response)
        {
            return response.ReadLlsdXml() is LlsdXml.Map map
                && Field(map, "success") is LlsdXml.Scalar<bool> { Data: true };
        }
    }
}
