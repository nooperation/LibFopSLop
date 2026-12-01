using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    internal sealed partial class ClientSession
    {
        private GridHttp MarketplaceHttp => _services.CapabilitiesHttp
            ?? throw new InvalidOperationException("Capability HTTP is not configured.");

        public async Task<MarketplaceMerchantStatus> GetMarketplaceMerchantStatusAsync(CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var status = await MarketplaceHttp.GetMarketplaceMerchantStatusAsync(context.Grants, stop.Token)
                .ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return status;
        }

        public async Task<IReadOnlyList<MarketplaceListing>> GetMarketplaceListingsAsync(CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var listings = await MarketplaceHttp.GetMarketplaceListingsAsync(context.Grants, stop.Token)
                .ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return listings;
        }

        public async Task<IReadOnlyList<MarketplaceListing>> GetMarketplaceListingAsync(int listingId,
            CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var listings = await MarketplaceHttp.GetMarketplaceListingAsync(context.Grants, listingId, stop.Token)
                .ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return listings;
        }

        public async Task<IReadOnlyList<MarketplaceListing>> CreateMarketplaceListingAsync(string name,
            Guid listingFolderId, Guid versionFolderId, int countOnHand, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var listings = await MarketplaceHttp.CreateMarketplaceListingAsync(context.Grants, name, listingFolderId,
                versionFolderId, countOnHand, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return listings;
        }

        public async Task<IReadOnlyList<MarketplaceListing>> UpdateMarketplaceListingAsync(int listingId,
            Guid listingFolderId, Guid versionFolderId, bool isListed, int countOnHand, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var listings = await MarketplaceHttp.UpdateMarketplaceListingAsync(context.Grants, listingId,
                listingFolderId, versionFolderId, isListed, countOnHand, stop.Token).ConfigureAwait(false);
            if (listings.Count == 0)
            {
                // An empty update reply is eventually-consistent: the viewer waits FORCE_UPDATE_TIMEOUT (5 s) and
                // fetches the listing directly (llmarketplacefunctions.cpp:1107-1115).
                await Task.Delay(TimeSpan.FromSeconds(5), _services.Time, stop.Token).ConfigureAwait(false);
                listings = await MarketplaceHttp.GetMarketplaceListingAsync(context.Grants, listingId, stop.Token)
                    .ConfigureAwait(false);
            }

            stop.Token.ThrowIfCancellationRequested();
            return listings;
        }

        public async Task<IReadOnlyList<MarketplaceListing>> AssociateMarketplaceInventoryAsync(int listingId,
            Guid listingFolderId, Guid versionFolderId, CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var listings = await MarketplaceHttp.AssociateMarketplaceInventoryAsync(context.Grants, listingId,
                listingFolderId, versionFolderId, stop.Token).ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return listings;
        }

        public async Task<IReadOnlyList<MarketplaceListing>> DeleteMarketplaceListingAsync(int listingId,
            CancellationToken token)
        {
            var context = GetRegionContext();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, context.Token);
            var listings = await MarketplaceHttp.DeleteMarketplaceListingAsync(context.Grants, listingId, stop.Token)
                .ConfigureAwait(false);
            stop.Token.ThrowIfCancellationRequested();
            return listings;
        }
    }
}
