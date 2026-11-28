using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        /// <summary>Downloads raw asset bytes through the viewer's ViewerAsset capability.</summary>
        public async Task<byte[]> GetViewerAssetAsync(ViewerAssetType type, Guid assetId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var bytes = await _services.CapabilitiesHttp!.GetViewerAssetAsync(context.Grants, type, assetId, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return bytes;
        }
    }
}