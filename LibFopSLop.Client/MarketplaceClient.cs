using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Client
{
    /// <summary>
    /// The viewer's Second Life Marketplace merchant API through the DirectDelivery capability
    /// (llmarketplacefunctions.cpp:770-1285). Lists, creates, updates, associates and deletes SLM listings;
    /// it does not perform the Marketplace web UI's folder/stock workflows.
    /// </summary>
    public sealed class MarketplaceClient
    {
        private readonly SecondLifeClient _client;

        internal MarketplaceClient(SecondLifeClient client)
        {
            _client = client;
        }

        private ClientSession Session => _client.GetConnectedSession();

        /// <summary>GET /merchant: merchant, not a merchant (404), unmigrated merchant (503), or a connection failure.</summary>
        public Task<MarketplaceMerchantStatus> GetMerchantStatusAsync(CancellationToken cancellationToken = default)
        {
            return Session.GetMarketplaceMerchantStatusAsync(cancellationToken);
        }

        /// <summary>GET /listings. Rows without an inventory folder id are omitted, as the viewer does.</summary>
        public Task<IReadOnlyList<MarketplaceListing>> GetListingsAsync(CancellationToken cancellationToken = default)
        {
            return Session.GetMarketplaceListingsAsync(cancellationToken);
        }

        /// <summary>GET /listing/{id}.</summary>
        public Task<IReadOnlyList<MarketplaceListing>> GetListingAsync(int listingId,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(listingId);
            return Session.GetMarketplaceListingAsync(listingId, cancellationToken);
        }

        /// <summary>POST /listings with the folder name and its inventory association.</summary>
        public Task<IReadOnlyList<MarketplaceListing>> CreateListingAsync(string name, Guid listingFolderId,
            Guid versionFolderId, int countOnHand, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(name);
            return Session.CreateMarketplaceListingAsync(name, listingFolderId, versionFolderId, countOnHand,
                cancellationToken);
        }

        /// <summary>PUT /listing/{id} with the activation state and inventory association.</summary>
        public Task<IReadOnlyList<MarketplaceListing>> UpdateListingAsync(int listingId, Guid listingFolderId,
            Guid versionFolderId, bool isListed, int countOnHand, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(listingId);
            return Session.UpdateMarketplaceListingAsync(listingId, listingFolderId, versionFolderId, isListed,
                countOnHand, cancellationToken);
        }

        /// <summary>PUT /associate_inventory/{id}; the body carries the folders but no stock count.</summary>
        public Task<IReadOnlyList<MarketplaceListing>> AssociateInventoryAsync(int listingId, Guid listingFolderId,
            Guid versionFolderId, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(listingId);
            return Session.AssociateMarketplaceInventoryAsync(listingId, listingFolderId, versionFolderId,
                cancellationToken);
        }

        /// <summary>DELETE /listing/{id}; the reply lists the deleted listings.</summary>
        public Task<IReadOnlyList<MarketplaceListing>> DeleteListingAsync(int listingId,
            CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(listingId);
            return Session.DeleteMarketplaceListingAsync(listingId, cancellationToken);
        }
    }
}
