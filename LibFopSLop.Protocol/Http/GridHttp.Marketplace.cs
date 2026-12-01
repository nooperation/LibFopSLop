namespace LibFopSLop.Protocol.Http
{
    public sealed partial class GridHttp
    {
        private const string DirectDeliveryCapability = "DirectDelivery";
        private const string JsonMediaType = "application/json";
        private const string LlsdMediaType = "application/llsd+xml";

        /// <summary>
        /// GET DirectDelivery/merchant. The viewer follows redirects for this request; 200 is a merchant, 404 is
        /// not a merchant and 503 is an unmigrated merchant (llmarketplacefunctions.cpp:770-846).
        /// </summary>
        public async Task<MarketplaceMerchantStatus> GetMarketplaceMerchantStatusAsync(RegionCapabilities grants,
            CancellationToken ct)
        {
            try
            {
                var response = await SendCapabilityAsync(grants, DirectDeliveryCapability, HttpMethod.Get, ct,
                    resource: "merchant", allowRedirect: true, throwOnHttpFailure: false,
                    headers: new Dictionary<string, string> { ["Accept"] = LlsdMediaType }).ConfigureAwait(false);
                var baseUri = MarketplaceRoute(grants, "merchant");
                for (var hop = 0; hop < 3 && IsRedirect(response.Status); hop++)
                {
                    if (response.Location is not { } location)
                    {
                        throw new GridException(GridErrorCode.RedirectNotSupported, response.Status);
                    }

                    // HttpClient reports relative redirect targets as relative URIs; resolve them like the viewer.
                    location = location.IsAbsoluteUri ? location : new Uri(baseUri, location);
                    baseUri = location;
                    if (IsHttpsCapability(location) == false || location.UserInfo.Length != 0
                        || location.Fragment.Length != 0)
                    {
                        throw new GridException(GridErrorCode.RedirectNotSupported, response.Status);
                    }

                    using var request = new HttpRequestMessage(HttpMethod.Get, location);
                    request.Headers.TryAddWithoutValidation("Accept", LlsdMediaType);
                    var next = await SendAsync(request, null, ct, headersOnly: false, allowRedirect: true,
                        throwOnHttpFailure: false).ConfigureAwait(false);
                    response = new CapabilityResponse(next.Status, next.MediaType, next.Body)
                    {
                        Location = next.Location,
                    };
                }

                var (code, description) = MarketplaceJson.ReadError(response.Body);
                return response.Status switch
                {
                    >= 200 and < 300 => new MarketplaceMerchantStatus(MarketplaceMerchantState.Merchant,
                        response.Status, code, description),
                    404 => new MarketplaceMerchantStatus(MarketplaceMerchantState.NotMerchant,
                        response.Status, code, description),
                    503 => new MarketplaceMerchantStatus(MarketplaceMerchantState.NotMigratedMerchant,
                        response.Status, code, description),
                    _ => new MarketplaceMerchantStatus(MarketplaceMerchantState.ConnectionFailure,
                        response.Status, code, description),
                };
            }
            catch (GridException error) when (error.Code != GridErrorCode.RedirectNotSupported)
            {
                return new MarketplaceMerchantStatus(MarketplaceMerchantState.ConnectionFailure,
                    error.HttpStatus, error.Code.ToString());
            }
        }

        public async Task<IReadOnlyList<MarketplaceListing>> GetMarketplaceListingsAsync(RegionCapabilities grants,
            CancellationToken ct)
        {
            var response = await SendJsonAsync(grants, HttpMethod.Get, "listings", null, ct).ConfigureAwait(false);
            return MarketplaceJson.ReadListings(response.Body, response.Status);
        }

        public async Task<IReadOnlyList<MarketplaceListing>> GetMarketplaceListingAsync(RegionCapabilities grants,
            int listingId, CancellationToken ct)
        {
            var response = await SendJsonAsync(grants, HttpMethod.Get, ListingResource(listingId), null, ct)
                .ConfigureAwait(false);
            return MarketplaceJson.ReadListings(response.Body, response.Status);
        }

        public async Task<IReadOnlyList<MarketplaceListing>> CreateMarketplaceListingAsync(RegionCapabilities grants,
            string name, Guid listingFolderId, Guid versionFolderId, int countOnHand, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(name);
            var body = MarketplaceJson.CreateListingBody(name, listingFolderId, versionFolderId, countOnHand);
            var response = await SendJsonAsync(grants, HttpMethod.Post, "listings", body, ct).ConfigureAwait(false);
            return MarketplaceJson.ReadListings(response.Body, response.Status);
        }

        public async Task<IReadOnlyList<MarketplaceListing>> UpdateMarketplaceListingAsync(RegionCapabilities grants,
            int listingId, Guid listingFolderId, Guid versionFolderId, bool isListed, int countOnHand, CancellationToken ct)
        {
            var body = MarketplaceJson.UpdateListingBody(listingId, listingFolderId, versionFolderId, isListed, countOnHand);
            var response = await SendJsonAsync(grants, HttpMethod.Put, ListingResource(listingId), body, ct)
                .ConfigureAwait(false);
            return MarketplaceJson.ReadListings(response.Body, response.Status);
        }

        public async Task<IReadOnlyList<MarketplaceListing>> AssociateMarketplaceInventoryAsync(
            RegionCapabilities grants, int listingId, Guid listingFolderId, Guid versionFolderId, CancellationToken ct)
        {
            var body = MarketplaceJson.AssociateInventoryBody(listingId, listingFolderId, versionFolderId);
            var response = await SendJsonAsync(grants, HttpMethod.Put, $"associate_inventory/{listingId}", body, ct)
                .ConfigureAwait(false);
            return MarketplaceJson.ReadListings(response.Body, response.Status);
        }

        public async Task<IReadOnlyList<MarketplaceListing>> DeleteMarketplaceListingAsync(RegionCapabilities grants,
            int listingId, CancellationToken ct)
        {
            var response = await SendJsonAsync(grants, HttpMethod.Delete, ListingResource(listingId), null, ct)
                .ConfigureAwait(false);
            return MarketplaceJson.ReadListings(response.Body, response.Status);
        }

        private async Task<CapabilityResponse> SendJsonAsync(RegionCapabilities grants, HttpMethod method, string resource,
            byte[]? body, CancellationToken ct)
        {
            return await SendCapabilityAsync(grants, DirectDeliveryCapability, method, ct, body,
                body is null ? null : JsonMediaType, resource,
                headers: new Dictionary<string, string> { ["Accept"] = JsonMediaType }).ConfigureAwait(false);
        }

        private static string ListingResource(int listingId)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(listingId);
            return $"listing/{listingId}";
        }

        private static Uri MarketplaceRoute(RegionCapabilities grants, string resource)
        {
            var endpoint = grants.Find(DirectDeliveryCapability)
                ?? throw new GridException(GridErrorCode.CapabilityNotGranted);
            var root = new UriBuilder(endpoint);
            root.Path = root.Path.TrimEnd('/') + "/";
            return new Uri(root.Uri, resource);
        }

        private static bool IsRedirect(int status)
        {
            return status is 301 or 302 or 303 or 307 or 308;
        }
    }
}
