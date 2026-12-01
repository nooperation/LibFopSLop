using System.Net;
using System.Text;
using System.Text.Json;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task MarketplaceMerchantStatusMapsViewerStatusesAndFollowsRedirects()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var merchantRequests = 0;
            grid.DirectDeliveryHandler = (request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("application/llsd+xml", string.Join(",", request.Headers.Accept));
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/marketplace/merchant-redirect")
                {
                    return Task.FromResult(GridFixture.Ok(string.Empty));
                }

                Assert.Equal("/marketplace/merchant", path);
                merchantRequests++;
                return Task.FromResult(merchantRequests switch
                {
                    1 => new HttpResponseMessage(HttpStatusCode.Found)
                    {
                        Headers = { Location = new Uri("/marketplace/merchant-redirect", UriKind.Relative) },
                    },
                    2 => new HttpResponseMessage(HttpStatusCode.NotFound),
                    3 => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                    _ => new HttpResponseMessage(HttpStatusCode.InternalServerError)
                    {
                        Content = new StringContent("""{"error_code":"invalid_merchant","error_description":"broken"}""",
                            Encoding.UTF8, "application/json"),
                    },
                });
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);

            try
            {
                await grid.ConnectAsync(client, token);
                Assert.Equal(MarketplaceMerchantState.Merchant,
                    (await client.Marketplace.GetMerchantStatusAsync(token)).State);
                Assert.Equal(MarketplaceMerchantState.NotMerchant,
                    (await client.Marketplace.GetMerchantStatusAsync(token)).State);
                Assert.Equal(MarketplaceMerchantState.NotMigratedMerchant,
                    (await client.Marketplace.GetMerchantStatusAsync(token)).State);
                var failure = await client.Marketplace.GetMerchantStatusAsync(token);
                Assert.Equal(MarketplaceMerchantState.ConnectionFailure, failure.State);
                Assert.Equal(500, failure.HttpStatus);
                Assert.Equal("invalid_merchant", failure.ErrorCode);
                Assert.Equal("broken", failure.ErrorDescription);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }

            using var withoutCapability = new NameGrid(GridFixture.Agent, "fixturebot");
            await using var missingClient = withoutCapability.CreateClient(enableDisplayNames: false);
            try
            {
                await withoutCapability.ConnectAsync(missingClient, token);
                var missing = await missingClient.Marketplace.GetMerchantStatusAsync(token);
                Assert.Equal(MarketplaceMerchantState.ConnectionFailure, missing.State);
                Assert.Equal("CapabilityNotGranted", missing.ErrorCode);
                Assert.Null(missing.HttpStatus);
            }
            finally
            {
                withoutCapability.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task MarketplaceListingsUseTheViewerRoutesBodiesAndParsing()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var folder = new Guid("11111111-1111-1111-1111-111111111111");
            var version = new Guid("22222222-2222-2222-2222-222222222222");
            var seen = new List<(string Method, string Path, string? ContentType, string Accept, string Body)>();
            grid.DirectDeliveryHandler = async (request, ct) =>
            {
                var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct);
                var path = request.RequestUri!.AbsolutePath;
                var method = request.Method.Method;
                lock (seen)
                {
                    seen.Add((method, path, request.Content?.Headers.ContentType?.MediaType,
                        string.Join(",", request.Headers.Accept), body));
                }

                return (method, path) switch
                {
                    ("GET", "/marketplace/listings") => Json(ListingsReply()),
                    ("POST", "/marketplace/listings") => Json(ListingsReply()),
                    ("GET", "/marketplace/listing/42") => Json(ListingsReply()),
                    ("PUT", "/marketplace/listing/42") => Json(ListingsReply()),
                    ("PUT", "/marketplace/associate_inventory/42") => Json(ListingsReply()),
                    ("DELETE", "/marketplace/listing/42") => Json(ListingsReply()),
                    _ => throw new Xunit.Sdk.XunitException($"Unexpected marketplace request {method} {path}."),
                };
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);

            try
            {
                await grid.ConnectAsync(client, token);
                var listings = await client.Marketplace.GetListingsAsync(token);
                AssertMarketplaceListing(Assert.Single(listings), folder, version);

                var created = await client.Marketplace.CreateListingAsync("My Folder", folder, version, 7, token);
                AssertMarketplaceListing(Assert.Single(created), folder, version);
                var fetched = await client.Marketplace.GetListingAsync(42, token);
                AssertMarketplaceListing(Assert.Single(fetched), folder, version);
                var updated = await client.Marketplace.UpdateListingAsync(42, folder, version, false, 5, token);
                AssertMarketplaceListing(Assert.Single(updated), folder, version);
                var associated = await client.Marketplace.AssociateInventoryAsync(42, folder, version, token);
                AssertMarketplaceListing(Assert.Single(associated), folder, version);
                var deleted = await client.Marketplace.DeleteListingAsync(42, token);
                AssertMarketplaceListing(Assert.Single(deleted), folder, version);

                Assert.Equal(new[]
                {
                    ("GET", "/marketplace/listings"),
                    ("POST", "/marketplace/listings"),
                    ("GET", "/marketplace/listing/42"),
                    ("PUT", "/marketplace/listing/42"),
                    ("PUT", "/marketplace/associate_inventory/42"),
                    ("DELETE", "/marketplace/listing/42"),
                }, seen.Select(call => (call.Method, call.Path)));

                foreach (var call in seen)
                {
                    Assert.Equal("application/json", call.Accept);
                }

                Assert.Null(seen[0].ContentType);
                Assert.Equal(string.Empty, seen[0].Body);
                Assert.Equal("application/json", seen[1].ContentType);
                using (var create = JsonDocument.Parse(seen[1].Body))
                {
                    var listing = create.RootElement.GetProperty("listing");
                    Assert.Equal("My Folder", listing.GetProperty("name").GetString());
                    var info = listing.GetProperty("inventory_info");
                    Assert.Equal(folder.ToString("D"), info.GetProperty("listing_folder_id").GetString());
                    Assert.Equal(version.ToString("D"), info.GetProperty("version_folder_id").GetString());
                    Assert.Equal(7, info.GetProperty("count_on_hand").GetInt32());
                }

                Assert.Equal("application/json", seen[3].ContentType);
                using (var update = JsonDocument.Parse(seen[3].Body))
                {
                    var listing = update.RootElement.GetProperty("listing");
                    Assert.Equal(42, listing.GetProperty("id").GetInt32());
                    Assert.False(listing.GetProperty("is_listed").GetBoolean());
                    Assert.Equal(5, listing.GetProperty("inventory_info").GetProperty("count_on_hand").GetInt32());
                }

                using (var associate = JsonDocument.Parse(seen[4].Body))
                {
                    var listing = associate.RootElement.GetProperty("listing");
                    Assert.Equal(42, listing.GetProperty("id").GetInt32());
                    Assert.False(listing.GetProperty("inventory_info").TryGetProperty("count_on_hand", out _));
                }

                Assert.Equal(string.Empty, seen[5].Body);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task MarketplaceUpdateWithAnEmptyReplyRefetchesAfterFiveSeconds()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var folder = new Guid("11111111-1111-1111-1111-111111111111");
            var version = new Guid("22222222-2222-2222-2222-222222222222");
            var updates = 0;
            var fetches = 0;
            grid.DirectDeliveryHandler = (request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path == "/marketplace/listing/42" && request.Method == HttpMethod.Put)
                {
                    updates++;
                    return Task.FromResult(Json("""{"listings":[]}"""));
                }

                if (path == "/marketplace/listing/42" && request.Method == HttpMethod.Get)
                {
                    fetches++;
                    return Task.FromResult(Json(ListingsReply()));
                }

                throw new Xunit.Sdk.XunitException("Unexpected marketplace request.");
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);

            try
            {
                await grid.ConnectAsync(client, token);
                var updating = client.Marketplace.UpdateListingAsync(42, folder, version, true, 3, token);
                await WaitForAsync(() => grid.Clock.HasOneShotTimer(TimeSpan.FromSeconds(5)), token);
                Assert.False(updating.IsCompleted);
                grid.Clock.Advance(TimeSpan.FromSeconds(5));
                AssertMarketplaceListing(Assert.Single(await updating), folder, version);
                Assert.Equal(1, updates);
                Assert.Equal(1, fetches);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static void AssertMarketplaceListing(MarketplaceListing listing, Guid folder, Guid version)
        {
            Assert.Equal(42, listing.Id);
            Assert.True(listing.IsListed);
            Assert.Equal("https://marketplace.secondlife.com/p/42", listing.EditUrl);
            Assert.Equal(folder, listing.ListingFolderId);
            Assert.Equal(version, listing.VersionFolderId);
            Assert.Equal(3, listing.CountOnHand);
        }

        private static string ListingsReply()
        {
            return """
                {"listings":[
                  {"id":9,"is_listed":true,"inventory_info":{"version_folder_id":"22222222-2222-2222-2222-222222222222"}},
                  {"id":42,"is_listed":true,"edit_url":"https://marketplace.secondlife.com/p/42",
                   "inventory_info":{"listing_folder_id":"11111111-1111-1111-1111-111111111111",
                   "version_folder_id":"22222222-2222-2222-2222-222222222222","count_on_hand":3}}
                ]}
                """;
        }

        private static HttpResponseMessage Json(string body)
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
        }
    }
}
