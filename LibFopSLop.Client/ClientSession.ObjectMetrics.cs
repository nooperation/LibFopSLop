using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        /// <summary>Reads the server resource weights (GetObjectCost capability) for up to 16 objects.</summary>
        public async Task<IReadOnlyList<ServerObjectCost>> GetObjectCostsAsync(IReadOnlyList<Guid> objectIds, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var rows = await _services.CapabilitiesHttp!.GetObjectCostsAsync(context.Grants, objectIds, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return rows;
        }

        /// <summary>Reads the server selection totals (ResourceCostSelected capability) for roots or individual prims.</summary>
        public async Task<SelectionCost> GetSelectionCostAsync(IReadOnlyList<Guid> objectIds, bool roots, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var cost = await _services.CapabilitiesHttp!.GetSelectionCostAsync(context.Grants, objectIds, roots, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return cost;
        }
    }
}