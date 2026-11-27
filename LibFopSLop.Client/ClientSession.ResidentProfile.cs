namespace LibFopSLop.Client
{
    public sealed record ResidentProfileReceivedEvent(ResidentProfile Profile) : ClientEvent;

    internal sealed partial class ClientSession
    {
        public async Task<ResidentProfile> GetResidentProfileAsync(Guid agentId, CancellationToken token)
        {
            var response = await SendCapabilityAsync("AgentProfile", HttpMethod.Get, token, null, null, agentId.ToString("D")).ConfigureAwait(false);
            var profile = ResidentProfile.Read(response.ReadLlsdXml(), agentId);
            _events.TryWrite(new ResidentProfileReceivedEvent(profile));
            return profile;
        }
    }
}
