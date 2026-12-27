using System.Net;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ExpiredCapabilityRefreshesTheSeedAndRetries()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.FailFutureRequests = 1;
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var refreshed = client.Subscribe<CapabilitiesRefreshedEvent>();
            await using var reader = refreshed.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                Assert.Equal(0, grid.FutureRequests);
                Assert.Equal(1, grid.SeedRequests);
                var response = await client.Capabilities.SendAsync("FutureCapability", HttpMethod.Get, token);
                Assert.Equal(200, response.Status);
                Assert.Equal("ok", Encoding.UTF8.GetString(response.Body.Span));
                Assert.Equal(2, grid.FutureRequests);
                Assert.Equal(2, grid.SeedRequests);
                Assert.True(await reader.MoveNextAsync());
                Assert.Contains("FutureCapability", reader.Current.Names);

                _ = await client.Capabilities.SendAsync("FutureCapability", HttpMethod.Get, token);
                Assert.Equal(3, grid.FutureRequests);
                Assert.Equal(2, grid.SeedRequests);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Theory]
        [InlineData(HttpStatusCode.Gone, 410)]
        [InlineData(HttpStatusCode.Forbidden, 403)]
        public async Task AisChildResourceAnswersDoNotRefreshTheCapabilitySeed(HttpStatusCode status, int expected)
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            var requests = 0;
            var folder = Guid.NewGuid();
            grid.InventoryHandler = (request, _) =>
            {
                requests++;
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal($"/inventory/category/{folder:D}/children", request.RequestUri!.AbsolutePath);
                Assert.Equal("?depth=0", request.RequestUri.Query);
                return Task.FromResult(new HttpResponseMessage(status));
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<GridException>(() =>
                    client.Inventory.FetchFolderAsync(folder, InventorySource.Personal, token));
                Assert.Equal(GridErrorCode.HttpFailure, error.Code);
                Assert.Equal(expected, error.HttpStatus);
                // AIS answers 410 for a deleted item/category and 403 for an over-limit folder; neither means the
                // capability URL expired (llaisapi.cpp:886-940), so the seed must not be fetched again.
                Assert.Equal(1, requests);
                Assert.Equal(1, grid.SeedRequests);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task SigningInAsksAgainWhenTheRegionDoesNotGrantCapabilities()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.FailSeedRequestNumber = 1;
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var failures = client.Subscribe<CapabilityRefreshFailedEvent>();
            await using var reader = failures.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                var connecting = grid.ConnectAsync(client, token);
                Assert.True(await reader.MoveNextAsync());
                Assert.Equal(2, reader.Current.NextAttempt);
                await AdvanceUntilAsync(grid, 2, token);
                await connecting;
                Assert.Equal(2, grid.SeedRequests);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ASessionThatGetsNoCapabilitiesIsSignedOut()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.FailEverySeedRequest = true;
            await using var client = grid.CreateClient(enableDisplayNames: false);
            try
            {
                var connecting = client.ConnectAsync("Fixture", "fixture-password", cancellationToken: token);
                // MAX_SEED_CAP_ATTEMPTS_BEFORE_ABORT (llstartup.cpp:328,1586-1614)
                await AdvanceUntilAsync(grid, 5, token);
                // The grid has made a session, so it is told
                await grid.Simulator.ExpectAsync(MessageId.UseCircuitCode, token);
                await grid.Simulator.ExpectAsync(MessageId.LogoutRequest, token);
                var error = await Assert.ThrowsAsync<ConnectionException>(() => connecting);
                Assert.Equal("HttpFailure", error.Code);
                Assert.Equal(5, grid.SeedRequests);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }

        private static async Task AdvanceUntilAsync(NameGrid grid, int seedRequests, CancellationToken token)
        {
            while (grid.SeedRequests < seedRequests)
            {
                grid.Clock.Advance(TimeSpan.FromMilliseconds(250));
                await Task.Delay(10, token);
            }
        }

        [Fact]
        public async Task FailedSeedRefreshPublishesDiagnosticsAndPreservesTheError()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.FailFutureRequests = 100;
            grid.FailSeedRequestNumber = 2;
            await using var client = grid.CreateClient(enableDisplayNames: false);
            using var failures = client.Subscribe<CapabilityRefreshFailedEvent>();
            await using var reader = failures.ReadAllAsync(token).GetAsyncEnumerator(token);
            try
            {
                await grid.ConnectAsync(client, token);
                var error = await Assert.ThrowsAsync<GridException>(() => client.Capabilities.SendAsync("FutureCapability", HttpMethod.Get, token));
                Assert.Equal(GridErrorCode.HttpFailure, error.Code);
                Assert.Equal(500, error.HttpStatus);
                Assert.True(await reader.MoveNextAsync());
                Assert.Equal("HttpFailure", reader.Current.Code);
                Assert.Equal(500, reader.Current.HttpStatus);
                Assert.Equal(2, grid.SeedRequests);
            }
            finally
            {
                grid.Simulator.ClosePeer();
            }
        }
    }
}
