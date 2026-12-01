using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        /// <summary>Reads a resident profile with the AgentProfile capability, the viewer's current profile path.</summary>
        public async Task<AgentProfileDocument> GetAgentProfileAsync(Guid agentId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var profile = await _services.CapabilitiesHttp!.GetAgentProfileAsync(context.Grants, agentId, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return profile;
        }
    }
}
