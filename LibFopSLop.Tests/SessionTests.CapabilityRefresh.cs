using System.Net;
using System.Text;
using LibFopSLop.Client;
using LibFopSLop.Protocol;
using LibFopSLop.Protocol.Http;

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
