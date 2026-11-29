using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        public async Task<AvatarDisplayName> GetResidentNameAsync(Guid agentId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            return await _services.CapabilitiesHttp!.GetDisplayNameAsync(context.Grants, agentId, stop.Token).ConfigureAwait(false);
        }

        public async Task<IReadOnlyList<AvatarDisplayName>> GetResidentNamesAsync(IReadOnlyList<Guid> agentIds, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            return await _services.CapabilitiesHttp!.GetDisplayNamesAsync(context.Grants, agentIds, stop.Token).ConfigureAwait(false);
        }

        public async Task<ResidentSearchResult> SearchResidentsAsync(string query, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            return await _services.CapabilitiesHttp!.SearchResidentsAsync(context.Grants, query, stop.Token).ConfigureAwait(false);
        }
    }
}
