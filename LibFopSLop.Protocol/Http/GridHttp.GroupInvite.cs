namespace LibFopSLop.Protocol.Http
{
    public sealed partial class GridHttp
    {
        /// <summary>
        /// Answers an offline group invitation with the AcceptGroupInvite or DeclineGroupInvite capability. The viewer only
        /// uses these for invitations that arrived offline; online invitations are answered through IM
        /// (llviewermessage.cpp:631-670, 584-628). Body: <c>{group: uuid}</c>, answer: <c>{success}</c>.
        /// </summary>
        public async Task<bool> RespondToOfflineGroupInviteAsync(RegionCapabilities grants, Guid groupId, bool accept, CancellationToken token)
        {
            if (groupId == Guid.Empty)
            {
                throw new ArgumentException("A group id is required.", nameof(groupId));
            }

            var body = System.Text.Encoding.UTF8.GetBytes(LlsdXml.Write(new LlsdXml.Map(new Dictionary<string, LlsdXml.Value>
            {
                ["group"] = new LlsdXml.Scalar<Guid>(groupId),
            })));
            var capability = accept ? "AcceptGroupInvite" : "DeclineGroupInvite";
            var response = await SendCapabilityAsync(grants, capability, HttpMethod.Post, token, body, LlsdXml.MediaType).ConfigureAwait(false);
            if (response.ReadLlsdXml() is not LlsdXml.Map map)
            {
                throw InvalidCapability(response.Status);
            }

            return Field(map, "success") switch
            {
                LlsdXml.Scalar<bool> flag => flag.Data,
                LlsdXml.Scalar<string> text => string.Equals(text.Data, "true", StringComparison.OrdinalIgnoreCase),
                _ => false,
            };
        }
    }
}
