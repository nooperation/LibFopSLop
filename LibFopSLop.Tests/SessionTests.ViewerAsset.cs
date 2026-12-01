using System.Net;
using LibFopSLop.Client;
using LibFopSLop.Protocol.Http;
using LibFopSLop.Protocol.Wire;

namespace LibFopSLop.Tests
{
    public sealed partial class SessionTests
    {
        [Fact]
        public async Task ViewerAssetWaitsForPromotedRegionCapabilities()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            var assetId = new Guid("f4000000-0000-0000-0000-000000000001");
            var expected = new byte[] { 1, 2, 3, 4, 5 };
            var requests = 0;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.ViewerAssetHandler = (request, _) =>
            {
                Interlocked.Increment(ref requests);
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal("/viewer-asset/", request.RequestUri!.AbsolutePath);
                Assert.Equal($"?texture_id={assetId:D}", request.RequestUri.Query);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(expected),
                });
            };
            await using var client = grid.CreateClient(enableDisplayNames: false);

            try
            {
                await grid.ConnectAsync(client, token);
                using var transitions = client.Subscribe<RegionTransitionStartedEvent>();
                await using var transitionReader = transitions.ReadAllAsync(token).GetAsyncEnumerator(token);

                grid.Simulator.Send(MessageId.CrossedRegion, 105,
                    CrossedRegionBody(GridFixture.Seed.AbsoluteUri, NeighborHandle, new System.Numerics.Vector3(10, 20, 30)),
                    PacketFlags.Reliable);
                await ExpectEventAsync<RegionTransitionStartedEvent>(transitionReader, item => item.Kind == "CrossedRegion");

                // The promotion has closed the old capability scope; StartCapabilities waits for the new circuit.
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);

                var fetch = client.Inventory.GetAssetAsync(assetId, ViewerAssetType.Texture, token);
                Assert.False(fetch.IsCompleted);
                Assert.Equal(0, Volatile.Read(ref requests));

                grid.Neighbor.Send(MessageId.RegionHandshake, 101, HandshakeBody("Asset Isle", 0));
                var reply = await grid.Neighbor.ExpectAsync(MessageId.RegionHandshakeReply, token);
                grid.Neighbor.Send(MessageId.AgentMovementComplete, 102, MovementBody(GridFixture.Agent, NeighborHandle));
                grid.Neighbor.Ack(103, reply.Sequence);

                Assert.Equal(expected, await fetch);
                Assert.Equal(1, Volatile.Read(ref requests));
                await WaitForAsync(() => grid.SeedRequests == 2, token);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }

        [Fact]
        public async Task ViewerAssetGivesUpAfterFiveMinutesWithoutRegionCapabilities()
        {
            using var deadline = Watchdog();
            var token = deadline.Token;
            using var grid = new NameGrid(GridFixture.Agent, "fixturebot");
            grid.ViewerAssetHandler = (_, _) => Task.FromException<HttpResponseMessage>(
                new Xunit.Sdk.XunitException("The asset request must not be sent."));
            await using var client = grid.CreateClient(enableDisplayNames: false);

            try
            {
                await grid.ConnectAsync(client, token);
                using var transitions = client.Subscribe<RegionTransitionStartedEvent>();
                await using var transitionReader = transitions.ReadAllAsync(token).GetAsyncEnumerator(token);

                grid.Simulator.Send(MessageId.CrossedRegion, 105,
                    CrossedRegionBody(GridFixture.Seed.AbsoluteUri, NeighborHandle, System.Numerics.Vector3.Zero),
                    PacketFlags.Reliable);
                await ExpectEventAsync<RegionTransitionStartedEvent>(transitionReader, item => item.Kind == "CrossedRegion");
                var useCircuit = await grid.Neighbor.ExpectAsync(MessageId.UseCircuitCode, token);
                grid.Neighbor.Ack(100, useCircuit.Sequence);

                var fetch = client.Inventory.GetAssetAsync(Guid.NewGuid(), ViewerAssetType.Texture, token);
                await WaitForAsync(() => grid.Clock.HasOneShotTimer(TimeSpan.FromMinutes(5)), token);
                grid.Clock.Advance(TimeSpan.FromMinutes(5));

                var error = await Assert.ThrowsAsync<GridException>(() => fetch);
                Assert.Equal(GridErrorCode.CapabilityNotGranted, error.Code);
            }
            finally
            {
                grid.Neighbor.ClosePeer();
                grid.Simulator.ClosePeer();
            }
        }
    }
}
